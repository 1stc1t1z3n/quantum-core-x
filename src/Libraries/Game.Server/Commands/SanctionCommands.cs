using CommandLine;
using QuantumCore.API;
using QuantumCore.API.Game;
using QuantumCore.Auth.Persistence;

namespace QuantumCore.Game.Commands;

/// <summary>The three commands that give a sanction (S2-50) and the one that lifts them; all go through <see cref="ISanctionService"/></summary>
internal static class SanctionCommandHelper
{
    public static async Task ApplyAsync(CommandContext<SanctionOptions> ctx, IAccountManager accounts,
        ISanctionService sanctions, SanctionKind kind, int minutes)
    {
        var target = ctx.Arguments.Target;
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(ctx.Arguments.Reason))
        {
            ctx.Player.SendChatInfo("Usage: the account, the minutes (0: until lifted) and the reason in quotes");
            return;
        }

        if (minutes < 0)
        {
            ctx.Player.SendChatInfo("The minutes cannot be negative");
            return;
        }

        var account = await accounts.FindByNameAsync(target);
        if (account is null)
        {
            ctx.Player.SendChatInfo("Account not found");
            return;
        }

        var endsAt = minutes == 0 ? (DateTime?)null : DateTime.UtcNow.AddMinutes(minutes);
        await sanctions.ApplyAsync(account.Id, kind, ctx.Arguments.Reason, ctx.Player.Name, endsAt);
        ctx.Player.SendChatInfo($"{kind} given to {account.Username}");
    }
}

public sealed class SanctionOptions
{
    [Value(0, Required = true)] public string? Target { get; set; }
    [Value(1)] public int Minutes { get; set; }
    [Value(2)] public string? Reason { get; set; }
}

public sealed class BanOptions
{
    [Value(0, Required = true)] public string? Target { get; set; }
    [Value(1)] public string? Reason { get; set; }
}

[Command("suspend", "Suspends an account: /suspend <account> <minutes, 0 until lifted> \"reason\"")]
public sealed class SuspendCommand(IAccountManager accounts, ISanctionService sanctions)
    : ICommandHandler<SanctionOptions>
{
    public Task ExecuteAsync(CommandContext<SanctionOptions> ctx) =>
        SanctionCommandHelper.ApplyAsync(ctx, accounts, sanctions, SanctionKind.SUSPEND, ctx.Arguments.Minutes);
}

[Command("ban", "Bans an account until it is lifted: /ban <account> \"reason\"")]
public sealed class BanCommand(IAccountManager accounts, ISanctionService sanctions) : ICommandHandler<BanOptions>
{
    public Task ExecuteAsync(CommandContext<BanOptions> ctx) =>
        SanctionCommandHelper.ApplyAsync(new CommandContext<SanctionOptions>(ctx.Player,
            new SanctionOptions { Target = ctx.Arguments.Target, Reason = ctx.Arguments.Reason }), accounts, sanctions,
            SanctionKind.BAN, 0);
}

[Command("mute", "Mutes an account in the chat: /mute <account> <minutes, 0 until lifted> \"reason\"")]
public sealed class MuteCommand(IAccountManager accounts, ISanctionService sanctions)
    : ICommandHandler<SanctionOptions>
{
    public Task ExecuteAsync(CommandContext<SanctionOptions> ctx) =>
        SanctionCommandHelper.ApplyAsync(ctx, accounts, sanctions, SanctionKind.MUTE, ctx.Arguments.Minutes);
}

[Command("lift", "Lifts the suspensions, bans and mutes in force of an account: /lift <account> [\"reason\"]")]
public sealed class LiftSanctionCommand(IAccountManager accounts, ISanctionService sanctions)
    : ICommandHandler<BanOptions>
{
    public async Task ExecuteAsync(CommandContext<BanOptions> ctx)
    {
        if (string.IsNullOrWhiteSpace(ctx.Arguments.Target))
        {
            ctx.Player.SendChatInfo("Usage: /lift <account> [\"reason\"]");
            return;
        }

        var account = await accounts.FindByNameAsync(ctx.Arguments.Target);
        if (account is null)
        {
            ctx.Player.SendChatInfo("Account not found");
            return;
        }

        var lifted = await sanctions.LiftAllAsync(account.Id, ctx.Player.Name, ctx.Arguments.Reason);
        ctx.Player.SendChatInfo($"{lifted} sanctions lifted from {account.Username}");
    }
}
