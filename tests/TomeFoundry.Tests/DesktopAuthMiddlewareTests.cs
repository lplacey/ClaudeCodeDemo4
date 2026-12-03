using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using TomeFoundry.UI.Hosting;

namespace TomeFoundry.Tests;

public sealed class DesktopAuthMiddlewareTests
{
    private const string Token = "0123456789ABCDEF";

    private static async Task<(HttpContext Context, bool NextCalled)> SendAsync(string path, string? query = null, string? cookie = null, string token = Token)
    {
        var nextCalled = false;
        var middleware = new DesktopAuthMiddleware(_ => { nextCalled = true; return Task.CompletedTask; },
            Options.Create(new DesktopOptions { LaunchToken = token }));
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query ?? "");
        if (cookie is not null)
        {
            context.Request.Headers.Cookie = $"{DesktopAuthMiddleware.CookieName}={cookie}";
        }

        context.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(context);
        return (context, nextCalled);
    }

    [Fact]
    public async Task RejectsRequestsWithoutTheCookie()
    {
        var (context, next) = await SendAsync("/");
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.False(next);
    }

    [Fact]
    public async Task RejectsAWrongCookieOrToken()
    {
        Assert.Equal(401, (await SendAsync("/", cookie: "nope")).Context.Response.StatusCode);
        Assert.Equal(401, (await SendAsync("/desktop-auth", "?token=nope")).Context.Response.StatusCode);
    }

    [Fact]
    public async Task ValidTokenSetsCookieAndRedirectsLocally()
    {
        var (context, _) = await SendAsync("/desktop-auth", $"?token={Token}&returnUrl=%2Fprojects");
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/projects", context.Response.Headers.Location);
        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains($"{DesktopAuthMiddleware.CookieName}={Token}", setCookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("https%3A%2F%2Fevil.example")]
    [InlineData("%2F%2Fevil.example")]
    [InlineData("%2F%5Cevil.example")]
    public async Task IgnoresNonLocalReturnUrls(string returnUrl)
    {
        var (context, _) = await SendAsync("/desktop-auth", $"?token={Token}&returnUrl={returnUrl}");
        Assert.Equal("/", context.Response.Headers.Location);
    }

    [Fact]
    public async Task AllowsRequestsWithTheCookie()
    {
        var (context, next) = await SendAsync("/projects", cookie: Token);
        Assert.True(next);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task DoesNothingWhenNoTokenIsConfigured()
    {
        var (_, next) = await SendAsync("/", token: "");
        Assert.True(next);
    }
}
