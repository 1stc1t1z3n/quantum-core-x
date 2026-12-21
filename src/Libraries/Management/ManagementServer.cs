using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace QuantumCore.Management;

public static class ManagementExtensions
{
    /// <summary>The internal HTTP of the process. Safe to call from every module: there is one server, and it is off without <c>Management:Address</c></summary>
    public static IServiceCollection AddManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ManagementServer>());
        return services;
    }
}

/// <summary>
/// The management API (ADR-007): its own Kestrel, on loopback or the internal network, separate from the packet port.
/// The handlers read the database or copies that the tick published; nothing here touches the world.
/// </summary>
public sealed partial class ManagementServer(
    IServiceProvider services, IConfiguration configuration, ILogger<ManagementServer> logger, TimeProvider? time = null) : IHostedService
{
    private WebApplication? _app;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The port it listens on (the real one when the configured is 0); null when off</summary>
    public int? Port { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var options = ManagementOptions.Read(configuration);
        if (options is null) return;
        var credentials = ManagementCredentials.Read(configuration);
        if (credentials.Count == 0)
        {
            LogNoCredentials(logger);
            return;
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = ManagementOptions.MaxBodyBytes;
            k.Limits.MaxRequestHeadersTotalSize = 8 * 1024;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
            k.Listen(options.Address, options.Port, listen =>
            {
                listen.Protocols = HttpProtocols.Http1AndHttp2;
                if (options.Certificate is { } certificate) listen.UseHttps(certificate);
            });
        });
        var app = builder.Build();
        var windows = new ConcurrentDictionary<ManagementScope, (long Minute, int Count)>();
        app.UseRouting();
        app.Use(async (http, next) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var scope = credentials.Identify(http.Request.Headers.Authorization.ToString());
            if (scope is null)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            if (http.GetEndpoint()?.Metadata.GetMetadata<RouteLimits>() is not { } limits)
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (limits.Scope != scope)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var minute = _time.GetUtcNow().ToUnixTimeSeconds() / 60;
            var window = windows.AddOrUpdate(scope.Value, (minute, 1), (_, old) => old.Minute == minute ? (minute, old.Count + 1) : (minute, 1));
            if (window.Count > options.RequestsPerMinute[scope.Value])
            {
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }

            ManagementJson.Limit(http, limits.MaxBody);
            await next();
        });
        var routes = new ManagementRoutes(app, services);
        foreach (var module in services.GetServices<IManagementModule>()) module.Map(routes);

        await app.StartAsync(cancellationToken);
        _app = app;
        Port = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses
            .Select(a => new Uri(a.Replace("[::]", "localhost").Replace("0.0.0.0", "localhost"))).FirstOrDefault()?.Port ?? options.Port;
        LogListening(logger, options.Address, Port.Value, options.Https);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is { } app) await app.StopAsync(cancellationToken);
        _app = null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Management:Address is set but no credential is: the management API stays off")]
    private static partial void LogNoCredentials(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Management API on {Address}:{Port} (https: {Https})")]
    private static partial void LogListening(ILogger logger, IPAddress address, int port, bool https);
}
