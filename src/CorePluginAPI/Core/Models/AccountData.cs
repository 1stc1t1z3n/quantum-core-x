namespace QuantumCore.API.Core.Models;

public class AccountData
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public short Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string DeleteCode { get; set; } = "";
    public AccountStatusData AccountStatus { get; set; } = null!;
    public DateTime? LastLogin { get; set; }

    /// <summary>"pt" or "en"; null until the player chooses one (<c>/language</c>): the game's default then</summary>
    public string? Language { get; set; }

    /// <summary>False for an account made on the site until the email is confirmed: it does not enter the game</summary>
    public bool EmailConfirmed { get; set; } = true;

    /// <summary>When the account is deleted, if its owner asked: it does not enter the game meanwhile</summary>
    public DateTime? DeletionDueAt { get; set; }
}