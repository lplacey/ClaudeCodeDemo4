using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using TomeFoundry.Application;

namespace TomeFoundry.UI.Hosting;

/// <summary>Bound from the "Desktop" configuration section. The desktop host sets a fresh token on every launch.</summary>
public sealed class DesktopOptions
{
    public const string Section = "Desktop";

    public string LaunchToken { get; set; } = "";
}

/// <summary>
/// In desktop mode Kestrel listens on 127.0.0.1, which any local process or user could reach.
/// The desktop window first opens /desktop-auth?token=..., which sets an HttpOnly cookie;
/// every other request without that cookie is rejected.
/// </summary>
public sealed class DesktopAuthMiddleware(RequestDelegate next, IOptions<DesktopOptions> options)
{
    public const string CookieName = "tf_desktop";
    public const string AuthPath = "/desktop-auth";

    public async Task InvokeAsync(HttpContext context)
    {
        var expected = options.Value.LaunchToken;
        if (string.IsNullOrEmpty(expected))
        {
            await next(context);
            return;
        }

        if (context.Request.Path.Equals(AuthPath, StringComparison.OrdinalIgnoreCase))
        {
            if (!Matches(context.Request.Query["token"], expected))
            {
                await RejectAsync(context);
                return;
            }

            context.Response.Cookies.Append(CookieName, expected, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true,
            });
            string? returnUrl = context.Request.Query["returnUrl"];
            context.Response.Redirect(IsLocalUrl(returnUrl) ? returnUrl! : "/");
            return;
        }

        if (!Matches(context.Request.Cookies[CookieName], expected))
        {
            await RejectAsync(context);
            return;
        }

        await next(context);
    }

    internal static bool IsLocalUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\");

    private static bool Matches(string? supplied, string expected) =>
        supplied is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(expected));

    private static Task RejectAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync($"This {AppInfo.Name} desktop session can only be used from the {AppInfo.Name} window.");
    }
}
