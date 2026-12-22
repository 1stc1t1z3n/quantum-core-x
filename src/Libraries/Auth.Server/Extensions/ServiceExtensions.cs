using QuantumCore.API;
using QuantumCore.Auth.Email;
using QuantumCore.API.PluginTypes;
using QuantumCore.Auth.Persistence.Extensions;
using QuantumCore.Caching.Extensions;
using QuantumCore.Extensions;
using QuantumCore.Management;

namespace QuantumCore.Auth.Extensions;

public static class ServiceExtensions
{
    public static IServiceCollection AddAuthServices(this IServiceCollection services)
    {
        services.AddPacketProvider<AuthPacketLocationProvider>(HostingOptions.MODE_AUTH);
        services.AddOptions<HostingOptions>(HostingOptions.MODE_AUTH).BindConfiguration("Hosting")
            .ConfigureCipher(HostingOptions.MODE_AUTH)
            .Validate(o => o.LoginLimitsAreValid, HostingOptions.LoginLimitsError)
            .Validate(o => o.MaxQueuedSendBytesIsValid, HostingOptions.MaxQueuedSendBytesError)
            .Validate(o => o.MinClientVersionIsValid, HostingOptions.MinClientVersionError).ValidateOnStart();
        services.AddAuthDatabase();
        services.AddManagement();
        services.AddSingleton<IManagementModule, AuthManagementModule>();
        services.AddSingleton<IManagementModule, AuthSiteAccountsModule>();
        services.AddSingleton<IEmailSender>(provider => provider.GetRequiredService<IConfiguration>()["Email:Folder"] is { Length: > 0 }
            ? ActivatorUtilities.CreateInstance<FolderEmailSender>(provider) : ActivatorUtilities.CreateInstance<SmtpEmailSender>(provider));
        services.AddHostedService<EmailOutboxWorker>();
        services.AddScoped<CacheStaffAccounts>();
        services.AddSingleton(provider => new DeleteCodeAttempts(provider.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<IDeleteCodeChecker, DeleteCodeVerifier>();
        services.AddQuantumCoreCaching();
        services.Scan(scan =>
        {
            scan.FromAssemblyOf<AuthServer>()
                .AddClasses(classes => classes.AssignableTo<IPacketHandler>())
                .AsImplementedInterfaces()
                .WithScopedLifetime();
        });

        return services;
    }
}
