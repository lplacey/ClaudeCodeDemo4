using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TomeFoundry.Application;
using TomeFoundry.Infrastructure;
using TomeFoundry.Infrastructure.Persistence;
using TomeFoundry.UI.Components;
using TomeFoundry.UI.Hosting;
using TomeFoundry.UI.Workspace;

namespace TomeFoundry.UI;

/// <summary>
/// The single composition root for both editions. The Web (Docker) host and the Desktop (WebView2) host
/// both call <see cref="Build"/>; only configuration differs between them.
/// </summary>
public static class AppHost
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, string? contentRootPath = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = contentRootPath,
        });
        configure?.Invoke(builder);

        // Serves static web assets straight from the build output when not published (no-op when published).
        builder.WebHost.UseStaticWebAssets();

        var mode = builder.Configuration.GetSection(HostingOptions.Section).Get<HostingOptions>()?.Mode ?? HostingMode.Cloud;
        ApplyStorageDefaults(builder.Configuration, mode, builder.Environment.ContentRootPath);

        var services = builder.Services;
        AddDataProtection(services, builder.Configuration, mode);
        services.Configure<HostingOptions>(builder.Configuration.GetSection(HostingOptions.Section));
        services.Configure<DesktopOptions>(builder.Configuration.GetSection(DesktopOptions.Section));
        services.AddRazorComponents()
            .AddInteractiveServerComponents(o => o.DetailedErrors = builder.Environment.IsDevelopment())
            // Autosave sends whole documents from the browser; allow long chapters (the default limit is 32 KB).
            .AddHubOptions(o => o.MaximumReceiveMessageSize = 16 * 1024 * 1024);
        services.AddApplication();
        services.AddInfrastructure(builder.Configuration);
        if (mode == HostingMode.Desktop)
        {
            // Automatic backups (catalog 16.5). The Docker edition is backed up from the host instead.
            services.AddHostedService<TomeFoundry.Infrastructure.Backup.BackupScheduler>();
        }

        services.AddSingleton<PanelRegistry>();
        services.AddSingleton<WorkspaceSessionService>();
        services.AddScoped<ServiceRunner>();
        services.AddScoped<CircuitConnection>();
        services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler>(sp => sp.GetRequiredService<CircuitConnection>());

        var app = builder.Build();

        if (mode == HostingMode.Desktop)
        {
            app.UseMiddleware<DesktopAuthMiddleware>();
        }

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error", createScopeForErrors: true);
        }

        app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
        app.UseAntiforgery();
        app.MapStaticAssets();
        app.MapTomeFoundryEndpoints();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        return app;
    }

    /// <summary>Creates or migrates the database and prepares storage. Call before <c>Run</c>/<c>StartAsync</c>.</summary>
    public static Task InitializeAsync(WebApplication app, CancellationToken cancellationToken = default) =>
        DatabaseInitializer.InitializeAsync(app.Services, cancellationToken);

    /// <summary>
    /// Desktop defaults to %LocalAppData%\{AppInfo.Id}; the cloud host defaults to App_Data under its content root
    /// (Docker overrides both with mounted volumes). The search index always stays on local disk.
    /// </summary>
    private static void ApplyStorageDefaults(ConfigurationManager configuration, HostingMode mode, string contentRoot)
    {
        var baseDir = mode == HostingMode.Desktop
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Id)
            : Path.Combine(contentRoot, "App_Data");

        if (string.IsNullOrWhiteSpace(configuration[$"{StorageOptions.Section}:MediaRoot"]))
        {
            configuration[$"{StorageOptions.Section}:MediaRoot"] = Path.Combine(baseDir, "Media");
        }

        if (string.IsNullOrWhiteSpace(configuration[$"{StorageOptions.Section}:IndexRoot"]))
        {
            configuration[$"{StorageOptions.Section}:IndexRoot"] = Path.Combine(baseDir, "Index");
        }

        if (string.IsNullOrWhiteSpace(configuration["DataProtection:KeysRoot"]))
        {
            configuration["DataProtection:KeysRoot"] = Path.Combine(baseDir, "Keys");
        }

        if (string.IsNullOrWhiteSpace(configuration[$"{BackupOptions.Section}:SettingsPath"]))
        {
            configuration[$"{BackupOptions.Section}:SettingsPath"] = Path.Combine(baseDir, "backup.json");
        }

        // Desktop backups go to Documents by default, away from the app's own data folder.
        if (string.IsNullOrWhiteSpace(configuration[$"{BackupOptions.Section}:DefaultFolder"]))
        {
            configuration[$"{BackupOptions.Section}:DefaultFolder"] = mode == HostingMode.Desktop
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"{AppInfo.Name} Backups")
                : Path.Combine(baseDir, "Backups");
        }
    }

    /// <summary>
    /// Persists the keys that protect Blazor circuits and antiforgery tokens (and, from Phase 1.8, sign-in cookies
    /// and the stored SMTP password) so they survive restarts. Docker mounts the folder as the /data/keys volume.
    /// </summary>
    private static void AddDataProtection(IServiceCollection services, IConfiguration configuration, HostingMode mode)
    {
        var keys = Directory.CreateDirectory(configuration["DataProtection:KeysRoot"]!);
        var dataProtection = services.AddDataProtection()
            .SetApplicationName(AppInfo.Id)
            .PersistKeysToFileSystem(keys);
        if (mode == HostingMode.Desktop && OperatingSystem.IsWindows())
        {
            dataProtection.ProtectKeysWithDpapi();
        }
    }
}
