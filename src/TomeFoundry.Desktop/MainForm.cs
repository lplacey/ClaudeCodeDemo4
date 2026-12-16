using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using TomeFoundry.Application;
using TomeFoundry.UI.Workspace;

namespace TomeFoundry.Desktop;

/// <summary>The main Tome Foundry window. Detached panels (window.open) become <see cref="PanelWindowForm"/>s.</summary>
internal sealed class MainForm : Form
{
    private readonly DesktopSession session;
    private readonly WebView2 webView = new() { Dock = DockStyle.Fill };
    private CoreWebView2Environment? environment;
    private bool closeConfirmed;

    public MainForm(DesktopSession session)
    {
        this.session = session;
        Text = AppInfo.Name;
        Icon = AppIcon.Load();
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1440, 900);
        MinimumSize = new Size(720, 480);
        Controls.Add(webView);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            var userDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Id, "WebView2");
            environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: userDataFolder);
            await webView.EnsureCoreWebView2Async(environment);
            Configure(webView.CoreWebView2);
            // Full-screen writing (catalog 2.5): the page asks for full screen; the window itself follows.
            webView.CoreWebView2.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(webView.CoreWebView2.ContainsFullScreenElement);
            webView.CoreWebView2.Navigate(session.StartUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show($"{AppInfo.Name} needs the Microsoft Edge WebView2 Runtime, which the installer provides.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    /// <summary>Shared settings for the main window and panel windows.</summary>
    internal void Configure(CoreWebView2 core)
    {
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached || Environment.GetEnvironmentVariable("TOMEFOUNDRY_DEVTOOLS") == "1";
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationStarting += (_, args) =>
        {
            // Only the app itself renders inside Tome Foundry windows; other links open in the default browser.
            if (!session.IsAppUrl(args.Uri) && args.Uri != "about:blank")
            {
                args.Cancel = true;
                OpenExternal(args.Uri);
            }
        };
    }

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!session.IsAppUrl(e.Uri) && e.Uri != "about:blank")
        {
            e.Handled = true;
            OpenExternal(e.Uri);
            return;
        }

        // Host the requested window in a native form. The deferral keeps the opener waiting until
        // the new WebView2 exists, so window.open() returns a live reference (used to detect closing).
        using var deferral = e.GetDeferral();
        var window = new PanelWindowForm(this, e.WindowFeatures);
        window.Show();
        await window.InitializeAsync(environment!);
        e.NewWindow = window.CoreWebView2;
        e.Handled = true;
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (closeConfirmed)
        {
            base.OnFormClosing(e);
            return;
        }

        // Save the layout before closing panel windows so they reopen next time instead of being re-docked.
        e.Cancel = true;
        closeConfirmed = true;
        try
        {
            await session.Services.GetRequiredService<WorkspaceSessionService>().SuspendPersistenceAsync();
        }
        catch (Exception)
        {
            // Closing must not be blocked by a failed save.
        }

        foreach (var window in System.Windows.Forms.Application.OpenForms.OfType<PanelWindowForm>().ToList())
        {
            window.Close();
        }

        Close();
    }

    private FormWindowState windowStateBeforeFullScreen = FormWindowState.Normal;

    private void SetFullScreen(bool on)
    {
        if (on)
        {
            windowStateBeforeFullScreen = WindowState;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal; // re-maximizing without a border covers the taskbar
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            WindowState = windowStateBeforeFullScreen;
        }
    }

    private static void OpenExternal(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeMailto))
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
    }
}
