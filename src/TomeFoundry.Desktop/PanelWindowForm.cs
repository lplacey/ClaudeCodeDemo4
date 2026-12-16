using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using TomeFoundry.Application;

namespace TomeFoundry.Desktop;

/// <summary>A native window for a detached workspace panel.</summary>
internal sealed class PanelWindowForm : Form
{
    private readonly MainForm owner;
    private readonly WebView2 webView = new() { Dock = DockStyle.Fill };

    public PanelWindowForm(MainForm owner, CoreWebView2WindowFeatures features)
    {
        this.owner = owner;
        // An owned window stays in front of the main window (and minimizes and restores with it),
        // but isn't topmost, so other applications can still cover it.
        Owner = owner;
        Text = AppInfo.Name;
        Icon = AppIcon.Load();
        ShowInTaskbar = true;
        MinimumSize = new Size(260, 240);
        StartPosition = FormStartPosition.Manual;

        var size = features.HasSize ? new Size((int)features.Width, (int)features.Height) : new Size(420, 640);
        var location = features.HasPosition ? new Point((int)features.Left, (int)features.Top) : new Point(owner.Left + 80, owner.Top + 80);
        Bounds = KeepOnScreen(new Rectangle(location, SizeFromClientSize(size)));
        Controls.Add(webView);
    }

    public CoreWebView2 CoreWebView2 => webView.CoreWebView2;

    public async Task InitializeAsync(CoreWebView2Environment environment)
    {
        await webView.EnsureCoreWebView2Async(environment);
        owner.Configure(webView.CoreWebView2);
        webView.CoreWebView2.DocumentTitleChanged += (_, _) => Text = webView.CoreWebView2.DocumentTitle;
        webView.CoreWebView2.WindowCloseRequested += (_, _) => Close();
    }

    private static Rectangle KeepOnScreen(Rectangle bounds)
    {
        var area = Screen.FromRectangle(bounds).WorkingArea;
        var width = Math.Min(bounds.Width, area.Width);
        var height = Math.Min(bounds.Height, area.Height);
        var x = Math.Clamp(bounds.X, area.Left, area.Right - width);
        var y = Math.Clamp(bounds.Y, area.Top, area.Bottom - height);
        return new Rectangle(x, y, width, height);
    }
}
