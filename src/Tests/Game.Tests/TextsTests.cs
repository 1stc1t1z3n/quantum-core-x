using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.Commands;
using QuantumCore.Tests;
using Xunit;

namespace Game.Tests;

/// <summary>The texts players read, in pt and en: every one complete, each player in its own language</summary>
public class TextsTests
{
    public static TheoryData<string> CoreTexts()
    {
        var data = new TheoryData<string>();
        foreach (var text in All(typeof(Texts))) data.Add(text.Id);
        return data;
    }

    private static IEnumerable<Text> All(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Text)).Select(f => (Text)f.GetValue(null)!);

    [Theory]
    [MemberData(nameof(CoreTexts))]
    public void EveryCoreText_HasBothLanguages_WithTheSamePlaceholders(string id)
    {
        var text = All(typeof(Texts)).Single(t => t.Id == id);
        text.Problem.Should().BeNull();
        text.Template(Language.Pt).Should().NotBeNullOrWhiteSpace();
        text.Template(Language.En).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TheKeys_AreUnique()
    {
        var ids = All(typeof(Texts)).Select(t => t.Id).ToList();
        ids.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("{0} de {1}", "{0} of {2}", "the languages take different placeholders")]
    [InlineData("{0}", "", "a translation is missing")]
    [InlineData("{0", "{0}", "the Pt template does not parse")]
    public void AWrongText_IsAProblem_NeverAnException(string pt, string en, string problem)
    {
        var text = new Text("test.wrong", pt, en);
        text.Problem.Should().Be(problem);
        var format = () => (text.Format(Language.En, 1), text.Format(Language.Pt, 1, 2, 3), text.Format(Language.En));
        format.Should().NotThrow();
    }

    [Fact]
    public void AMissingTranslation_GoesOutInPortuguese()
    {
        var text = new Text("test.missing", "Olá {0}", "");
        text.Format(Language.En, "Ana").Should().Be("Olá Ana");
    }

    [Fact]
    public void FewerArgumentsThanTheTemplateTakes_SendsTheTemplate()
    {
        var text = new Text("test.args", "{0} e {1}", "{0} and {1}");
        text.Format(Language.En, "a").Should().Be("{0} and {1}");
        text.Format(Language.En, "a", "b").Should().Be("a and b");
    }

    [Fact]
    public void Numbers_AreFormattedTheSameInEveryLanguage()
    {
        var text = new Text("test.number", "{0:N0} yang, {1}", "{0:N0} yang, {1}");
        text.Format(Language.Pt, 1234567, 1.5).Should().Be("1,234,567 yang, 1.5");
        new Text("test.braces", "{{literal}}", "{{literal}}").Format(Language.En).Should().Be("{literal}");
    }

    [Fact]
    public void TwoPlayers_InDifferentLanguages_ReadTheSameEvent_EachInItsOwn()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        world.Connections[0].Locale = "pt";
        world.Connections[1].Locale = "en";
        foreach (var c in world.Connections) c.Packets = [];
        var text = new Text("test.event", "O {0} chegou.", "{0} has arrived.");

        var line = text.Line("Rei"); // formatted once per language, for any number of players
        foreach (var player in world.Players) player.SendText(line);
        world.Players[0].SendText(text, "Rei");
        world.Players[1].SendText(text, "Rei");

        static IEnumerable<string> Lines(FakeConnection c) => c.Packets!.OfType<ChatOutcoming>().Select(m => m.Message);
        Lines(world.Connections[0]).Should().Equal("O Rei chegou.", "O Rei chegou.");
        Lines(world.Connections[1]).Should().Equal("Rei has arrived.", "Rei has arrived.");
    }

    [Theory]
    [InlineData("EN", "en", "Language: English.")]
    [InlineData("pt", "pt", "Idioma: português.")]
    public async Task TheLanguageCommand_ChangesTheConnection_AndKeepsItWithTheAccountAsync(string argument,
        string locale, string reply)
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var connection = world.Connections[0];
        connection.AccountId = Guid.NewGuid();
        connection.Locale = locale == "en" ? "pt" : "en";
        connection.Packets = [];
        var writer = Substitute.For<IAccountLanguageWriter>();

        await new LanguageCommand(writer, TimeProvider.System, Substitute.For<ILogger<LanguageCommand>>()).ExecuteAsync(
            new CommandContext<LanguageCommandOptions>(world.Players[0], new LanguageCommandOptions { Language = argument }));

        connection.Locale.Should().Be(locale);
        connection.Packets.OfType<ChatOutcoming>().Select(m => m.Message).Should().Equal(reply);
        await writer.Received(1).SaveAsync(connection.AccountId.Value, Languages.Parse(locale)!.Value,
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("de")]
    public async Task AnotherLanguage_GetsTheUsage_AndChangesNothingAsync(string? argument)
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var connection = world.Connections[0];
        connection.AccountId = Guid.NewGuid();
        connection.Locale = "en";
        connection.Packets = [];
        var writer = Substitute.For<IAccountLanguageWriter>();

        await new LanguageCommand(writer, TimeProvider.System, Substitute.For<ILogger<LanguageCommand>>()).ExecuteAsync(
            new CommandContext<LanguageCommandOptions>(world.Players[0], new LanguageCommandOptions { Language = argument }));

        connection.Locale.Should().Be("en");
        connection.Packets.OfType<ChatOutcoming>().Select(m => m.Message).Should().Equal("Usage: /language pt|en");
        await writer.DidNotReceiveWithAnyArgs().SaveAsync(default, default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenTheAuthServerDoesNotKeepIt_ThePlayerIsTold_AndTheLanguageStaysForTheSessionAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var connection = world.Connections[0];
        connection.AccountId = Guid.NewGuid();
        connection.Locale = "pt";
        connection.Packets = [];
        var writer = Substitute.For<IAccountLanguageWriter>();
        writer.SaveAsync(default, default, CancellationToken.None).ReturnsForAnyArgs(Task.FromException(new HttpRequestException("down")));

        await new LanguageCommand(writer, TimeProvider.System, Substitute.For<ILogger<LanguageCommand>>()).ExecuteAsync(
            new CommandContext<LanguageCommandOptions>(world.Players[0], new LanguageCommandOptions { Language = "en" }));

        connection.Locale.Should().Be("en");
        connection.Packets.OfType<ChatOutcoming>().Select(m => m.Message).Should()
            .Equal("Language: English.", Texts.LanguageNotSaved.Format(Language.En));
    }
    private static Task RunAsync(LanguageCommand command, IPlayerEntity player, string language) =>
        command.ExecuteAsync(new CommandContext<LanguageCommandOptions>(player, new LanguageCommandOptions { Language = language }));

    [Fact]
    public async Task TheSameLanguage_IsNotSavedAgainAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        world.Connections[0].AccountId = Guid.NewGuid();
        world.Connections[0].Locale = "pt";
        var writer = Substitute.For<IAccountLanguageWriter>();
        var command = new LanguageCommand(writer, new FakeTimeProvider(), Substitute.For<ILogger<LanguageCommand>>());

        await RunAsync(command, world.Players[0], "pt");

        await writer.DidNotReceiveWithAnyArgs().SaveAsync(default, default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ChangesInsideTheWait_ChangeTheConnectionAtOnce_AndTheLastIsSavedWhenItEndsAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var connection = world.Connections[0];
        connection.AccountId = Guid.NewGuid();
        connection.Locale = "pt";
        var writer = Substitute.For<IAccountLanguageWriter>();
        var clock = new FakeTimeProvider();
        var command = new LanguageCommand(writer, clock, Substitute.For<ILogger<LanguageCommand>>());

        await RunAsync(command, world.Players[0], "en"); // saved at once
        var waiting = RunAsync(command, world.Players[0], "pt");
        connection.Locale.Should().Be("pt");
        waiting.IsCompleted.Should().BeFalse("the second save waits for the interval");
        await RunAsync(command, world.Players[0], "en"); // inside the wait: only the connection
        await RunAsync(command, world.Players[0], "pt");
        connection.Locale.Should().Be("pt");
        await writer.Received(1).SaveAsync(connection.AccountId!.Value, Arg.Any<Language>(), Arg.Any<CancellationToken>());

        clock.Advance(LanguageCommand.SaveInterval);
        await waiting;

        Received.InOrder(() =>
        {
            _ = writer.SaveAsync(connection.AccountId!.Value, Language.En, Arg.Any<CancellationToken>());
            _ = writer.SaveAsync(connection.AccountId!.Value, Language.Pt, Arg.Any<CancellationToken>());
        });
        await writer.Received(2).SaveAsync(connection.AccountId!.Value, Arg.Any<Language>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BackToTheSavedLanguageInsideTheWait_SavesNothingMoreAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var connection = world.Connections[0];
        connection.AccountId = Guid.NewGuid();
        connection.Locale = "pt";
        var writer = Substitute.For<IAccountLanguageWriter>();
        var clock = new FakeTimeProvider();
        var command = new LanguageCommand(writer, clock, Substitute.For<ILogger<LanguageCommand>>());

        await RunAsync(command, world.Players[0], "en");
        var waiting = RunAsync(command, world.Players[0], "pt");
        await RunAsync(command, world.Players[0], "en");
        clock.Advance(LanguageCommand.SaveInterval);
        await waiting;

        await writer.Received(1).SaveAsync(connection.AccountId!.Value, Language.En, Arg.Any<CancellationToken>());
        await writer.Received(1).SaveAsync(connection.AccountId!.Value, Arg.Any<Language>(), Arg.Any<CancellationToken>());
    }
}
