using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using TomeFoundry.Application;
using TomeFoundry.UI;

namespace TomeFoundry.Desktop;

/// <summary>
/// Windows desktop host: runs the same ASP.NET Core app as the Docker edition on a random loopback port,
/// protected by a per-launch token, and shows it in WebView2 windows.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // One instance per Windows user: the search index and the per-user LocalDB instance are not shared between processes.
        using var singleInstance = new Mutex(initiallyOwned: true, $@"Local\{AppInfo.Id}.Desktop.{Environment.UserName}", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show($"{AppInfo.Name} is already running.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        var launchToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        WebApplication app;
        try
        {
            app = AppHost.Build(args, builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Hosting:Mode"] = "Desktop",
                    ["Desktop:LaunchToken"] = launchToken,
                });
                builder.WebHost.UseUrls("http://127.0.0.1:0");
            }, contentRootPath: AppContext.BaseDirectory);

            AppHost.InitializeAsync(app).GetAwaiter().GetResult();
            app.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"{AppInfo.Name} could not start.\n\n" + ex.Message +
                "\n\nThe desktop edition needs SQL Server Express LocalDB, which the installer provides.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            System.Windows.Forms.Application.Run(new MainForm(new DesktopSession(new Uri(address), launchToken, app.Services)));
            return 0;
        }
        finally
        {
            app.StopAsync().Wait(TimeSpan.FromSeconds(5));
            ((IAsyncDisposable)app).DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }
    }
}

/// <summary>Where the in-process server is listening and the token that unlocks it.</summary>
internal sealed record DesktopSession(Uri BaseAddress, string LaunchToken, IServiceProvider Services)
{
    public bool IsAppUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        Uri.Compare(uri, BaseAddress, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    public string StartUrl => new Uri(BaseAddress, $"/desktop-auth?token={LaunchToken}&returnUrl=%2F").ToString();
}
