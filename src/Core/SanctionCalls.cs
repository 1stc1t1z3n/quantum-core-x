namespace QuantumCore;

/// <summary>The calls of the game to the auth server about sanctions (S2-50): the bodies, and where they go</summary>
public static class SanctionCalls
{
    public const string Prefix = "/internal/sanctions";
    public const string Apply = Prefix + "/apply";
    public const string Lift = Prefix + "/lift";
    public const string LiftAll = Prefix + "/lift-all";
    public const string LoginBlock = Prefix + "/login-block";
    public const string Mute = Prefix + "/mute";
    public const string BlockedAmong = Prefix + "/blocked-among";
    public const string History = Prefix + "/history";
    public const string FindAccount = Prefix + "/find-account";
    public const string FindByCommand = Prefix + "/find-by-command";

    /// <summary>The most accounts one call of the check of open sessions may bring</summary>
    public const int MaxAccounts = 20_000;
}

public sealed record ApplySanctionRequest(Guid AccountId, API.SanctionKind Kind, string Reason, string Author,
    DateTime? EndsAt, Guid? CommandId = null);

public sealed record LiftSanctionRequest(Guid SanctionId, string Author, string? Reason, Guid? CommandId = null);

public sealed record FindByCommandRequest(Guid CommandId);

public sealed record LiftAllSanctionsRequest(Guid AccountId, string Author, string? Reason, API.SanctionKind? Kind);

public sealed record SanctionAccountRequest(Guid AccountId);

public sealed record BlockedAmongRequest(IReadOnlyList<Guid> AccountIds);

public sealed record FindAccountRequest(string Username);

/// <summary>A yes or a no, a count or an id: the answers that are not a sanction or a list of them</summary>
public sealed record SanctionValue<T>(T? Value);
