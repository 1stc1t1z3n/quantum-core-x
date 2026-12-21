using CommandLine;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game;

namespace QuantumCore.Game.Commands;

/// <summary>
/// The language of the server's texts (and of the NPC names), "pt" or "en": right away on this connection, and kept
/// with the account for the next logins. The save is the auth server's; the command waits for it off the tick.
/// </summary>
[Command("language", "Sets the language of the game: /language pt|en")]
[CommandNoPermission]
public sealed class LanguageCommand(IAccountLanguageWriter writer, ILogger<LanguageCommand> logger)
    : ICommandHandler<LanguageCommandOptions>
{
    public async Task ExecuteAsync(CommandContext<LanguageCommandOptions> context)
    {
        var player = context.Player;
        if (Languages.Parse(context.Arguments.Language) is not { } language)
        {
            player.SendText(Texts.LanguageUsage);
            return;
        }

        player.Connection.Locale = Languages.Code(language);
        player.SendText(Texts.LanguageChanged);
        if (player.Connection.AccountId is not { } accountId) return;

        try
        {
            await writer.SaveAsync(accountId, language);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The language of {Player} could not be saved", player.Name);
            player.SendText(Texts.LanguageNotSaved);
        }
    }
}

public class LanguageCommandOptions
{
    [Value(0)] public string? Language { get; set; }
}
