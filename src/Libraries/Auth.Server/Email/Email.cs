using System.Net;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;

namespace QuantumCore.Auth.Email;

public sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Sends one email. Which one is configured decides it: <c>Email:Smtp:*</c> or <c>Email:Folder</c> (development and tests)</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken token);
}

/// <summary>
/// SMTP with .NET's own <see cref="SmtpClient"/> (no new dependency): <c>Email:Smtp:Host</c>, <c>Port</c> (587), <c>User</c>, <c>PasswordFile</c> or
/// <c>Password</c>, <c>From</c>; STARTTLS is always on. It does not do OAuth or modern providers' API: if one is chosen, a sender for it replaces this.
/// </summary>
public sealed class SmtpEmailSender(IConfiguration configuration) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(message);
        var section = configuration.GetSection("Email:Smtp");
        using var client = new SmtpClient(section["Host"], int.TryParse(section["Port"], out var port) ? port : 587) { EnableSsl = true };
        var password = section["PasswordFile"] is { Length: > 0 } file ? (await File.ReadAllTextAsync(file, token)).Trim() : section["Password"];
        if (section["User"] is { Length: > 0 } user) client.Credentials = new NetworkCredential(user, password);
        using var mail = new MailMessage(section["From"]!, message.To, message.Subject, message.Body);
        await client.SendMailAsync(mail, token);
    }
}

/// <summary>Writes each email as a text file in <c>Email:Folder</c>: for development and tests, where nothing must leave the machine</summary>
public sealed class FolderEmailSender(IConfiguration configuration) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(message);
        var folder = configuration["Email:Folder"]!;
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.txt"),
            $"To: {message.To}\nSubject: {message.Subject}\n\n{message.Body}", token);
    }
}

/// <summary>Sends what is waiting in the outbox, again later when it fails, and erases the content of what was sent (the codes are in it)</summary>
public sealed partial class EmailOutboxWorker(IServiceScopeFactory scopes, IEmailSender sender, ILogger<EmailOutboxWorker> logger, TimeProvider? time = null) : BackgroundService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), _time);
        do
        {
            try
            {
                await SendDueAsync(stoppingToken);
            }
            catch (Exception e) when (e is DbUpdateException or InvalidOperationException or IOException)
            {
                LogFailed(logger, e.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task SendDueAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var row in await db.EmailOutbox.Where(x => x.SentAt == null && x.NextAttemptAt <= now && x.Attempts < 8).Take(20).ToListAsync(token))
        {
            try
            {
                await sender.SendAsync(new EmailMessage(row.Recipient, row.Subject, row.Body), token);
                row.SentAt = now;
                row.Recipient = row.Subject = row.Body = ""; // nothing of the owner or of the code stays
            }
            catch (Exception e) when (e is SmtpException or IOException or InvalidOperationException)
            {
                row.Attempts++;
                row.NextAttemptAt = now.AddSeconds(Math.Min(3600, 15 * Math.Pow(2, row.Attempts))); // the address is not logged
                LogFailed(logger, e.GetType().Name);
            }
        }

        await db.SaveChangesAsync(token);
        await db.EmailOutbox.Where(x => x.SentAt < now.AddDays(-7)).ExecuteDeleteAsync(token);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An email could not be sent ({Reason}); it is tried again")]
    private static partial void LogFailed(ILogger logger, string reason);
}

/// <summary>The emails of the account, in Portuguese (Portugal) and in English, kept together. Only the code is put in</summary>
public static class EmailTexts
{
    public static EmailMessage ConfirmEmail(string to, string language, string code) => Pick(language,
        new(to, "Confirma o teu email", $"O teu código de confirmação é {code}. Vale 24 horas. Se não foste tu, ignora esta mensagem."),
        new(to, "Confirm your email", $"Your confirmation code is {code}. It is valid for 24 hours. If it was not you, ignore this message."));

    public static EmailMessage ResetPassword(string to, string language, string code) => Pick(language,
        new(to, "Código para a nova palavra-passe", $"O teu código é {code}. Vale 30 minutos e só serve uma vez. Se não pediste, ignora esta mensagem: a tua palavra-passe não mudou."),
        new(to, "Code for your new password", $"Your code is {code}. It is valid for 30 minutes and works once. If you did not ask for it, ignore this message: your password has not changed."));

    public static EmailMessage PasswordChanged(string to, string language) => Pick(language,
        new(to, "A tua palavra-passe mudou", "A palavra-passe da tua conta foi mudada. Se não foste tu, usa já a recuperação de palavra-passe e fala com a equipa."),
        new(to, "Your password was changed", "The password of your account was changed. If it was not you, use password recovery now and contact the team."));

    private static EmailMessage Pick(string language, EmailMessage pt, EmailMessage en) => language == "pt" ? pt : en;
}
