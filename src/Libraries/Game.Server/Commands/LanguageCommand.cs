using System.Runtime.CompilerServices;
using CommandLine;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game;

namespace QuantumCore.Game.Commands;

/// <summary>
/// The language of the server's texts (and of the NPC names), "pt" or "en": right away on this connection, and kept
/// with the account for the next logins. The save is the auth server's; the command waits for it off the tick.
/// A connection saves at most once every <see cref="SaveInterval"/>, and not at all when the language did not change:
/// changes inside the wait only change the connection, and the last one is saved when the wait ends.
/// </summary>
[Command("language", "Sets the language of the game: /language pt|en")]
[CommandNoPermission]
public sealed class LanguageCommand(IAccountLanguageWriter writer, TimeProvider time, ILogger<LanguageCommand> logger)
    : ICommandHandler<LanguageCommandOptions>
{
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(5);

    /// <summary>What the account has kept, per connection; only touched on the tick (the awaits come back to it)</summary>
    private sealed class Saving
    {
        public Language Saved;
        public bool Busy;
        public DateTimeOffset NextAt;
    }

    private static readonly ConditionalWeakTable<IGameConnection, Saving> States = new();

    public async Task ExecuteAsync(CommandContext<LanguageCommandOptions> context)
    {
        var player = context.Player;
        if (Languages.Parse(context.Arguments.Language) is not { } language)
        {
            player.SendText(Texts.LanguageUsage);
            return;
        }

        var connection = player.Connection;
        // before the change: what the connection has is what the account has (or the default it would get)
        var state = States.GetValue(connection, static c => new Saving { Saved = Languages.Of(c) });
        connection.Locale = Languages.Code(language);
        player.SendText(Texts.LanguageChanged);
        if (state.Busy || connection.AccountId is not { } accountId) return; // a save in progress takes the last choice

        state.Busy = true;
        try
        {
            while (Languages.Of(connection) is var wanted && wanted != state.Saved)
            {
                var wait = state.NextAt - time.GetUtcNow();
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, time);
                    continue;
                }

                state.NextAt = time.GetUtcNow() + SaveInterval;
                try
                {
                    await writer.SaveAsync(accountId, wanted);
                    state.Saved = wanted;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "The language of {Player} could not be saved", player.Name);
                    player.SendText(Texts.LanguageNotSaved);
                    return; // the next /language tries again
                }
            }
        }
        finally
        {
            state.Busy = false;
        }
    }
}

public class LanguageCommandOptions
{
    [Value(0)] public string? Language { get; set; }
}
