using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;

namespace QuantumCore.Management;

/// <summary>
/// <c>Management:Address</c> (for example <c>http://127.0.0.1:8480</c>): without it the API is off. <c>http</c> only on
/// loopback; any other address needs <c>https</c> and a certificate (<c>Management:Certificate:Path</c>, and the path of a file with
/// its password in <c>Management:Certificate:PasswordFile</c>).
/// </summary>
public sealed class ManagementOptions
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxResponseBytes = 1024 * 1024;

    public required IPAddress Address { get; init; }
    public required int Port { get; init; }
    public required bool Https { get; init; }
    public X509Certificate2? Certificate { get; init; }

    /// <summary>Requests a minute for each credential scope (the site gets many: every visit to the public pages asks)</summary>
    public IReadOnlyDictionary<ManagementScope, int> RequestsPerMinute { get; init; } = Defaults;

    private static readonly Dictionary<ManagementScope, int> Defaults = new()
    {
        [ManagementScope.Site] = 6000, [ManagementScope.Read] = 600, [ManagementScope.Command] = 120,
    };

    /// <summary>Null when the API is off; throws when what is configured is not allowed</summary>
    public static ManagementOptions? Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration["Management:Address"];
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.AbsolutePath != "/" || uri.Port < 0) // 0: any free port, for the tests
        {
            throw new InvalidOperationException("Management:Address: an address like http://127.0.0.1:8480");
        }

        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
        {
            throw new InvalidOperationException("Management:Address: the host has to be an IP address");
        }

        var https = uri.Scheme == "https";
        if (!https && !IPAddress.IsLoopback(ip))
        {
            throw new InvalidOperationException("Management:Address: http is only allowed on 127.0.0.1 or ::1; use https");
        }

        X509Certificate2? certificate = null;
        if (https)
        {
            var path = configuration["Management:Certificate:Path"];
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("Management:Certificate:Path: https needs a certificate");
            var passwordFile = configuration["Management:Certificate:PasswordFile"];
            var password = string.IsNullOrWhiteSpace(passwordFile) ? null : File.ReadAllText(passwordFile).Trim();
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password);
        }

        var perMinute = Defaults.ToDictionary(d => d.Key, d =>
            int.TryParse(configuration[$"Management:RequestsPerMinute:{d.Key}"], out var n) && n > 0 ? n : d.Value);
        return new ManagementOptions { Address = ip, Port = uri.Port, Https = https, Certificate = certificate, RequestsPerMinute = perMinute };
    }
}
