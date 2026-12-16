using Microsoft.AspNetCore.Builder;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.Routing;
using TomeFoundry.Application;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Research;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Infrastructure.Persistence;
using TomeFoundry.UI.Workspace;

namespace TomeFoundry.UI.Hosting;

public static class Endpoints
{
    public static IEndpointRouteBuilder MapTomeFoundryEndpoints(this IEndpointRouteBuilder app)
    {
        // Images and other files from the file store. Access follows the owning project's permissions.
        // Only recognised images and PDFs are shown in the browser; any other research file is always downloaded
        // (?download=1 downloads those too), so an uploaded HTML or SVG file can never run as part of the app.
        app.MapGet("/media/{id:guid}", async (Guid id, bool? download, MediaService media, HttpContext http, CancellationToken ct) =>
        {
            var content = await media.OpenAsync(id, ct);
            if (content is null)
            {
                return Results.NotFound();
            }

            // A media id never changes content (a new cover gets a new id), so it can be cached for a long time.
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (download == true || !content.CanShowInline)
            {
                http.Response.Headers.ContentSecurityPolicy = "sandbox";
                return Results.Stream(content.Content, content.CanShowInline ? content.ContentType : MediaService.OctetStream,
                    fileDownloadName: content.FileName, enableRangeProcessing: true);
            }

            http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = content.FileName }.ToString();
            return Results.Stream(content.Content, content.ContentType, enableRangeProcessing: true);
        });

        // Container health check (also used by `TomeFoundry.Web --health-check`).
        app.MapGet("/healthz", async (TomeFoundryDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct)
                ? Results.Text("Healthy")
                : Results.Text("Database unavailable", statusCode: StatusCodes.Status503ServiceUnavailable));

        // Sent by a detached panel window (navigator.sendBeacon) when it closes, so the panel returns to its sidebar.
        app.MapPost("/workspace/panels/{panelId}/redock", async (string panelId, HttpRequest request, ICurrentUser user, WorkspaceSessionService sessions) =>
        {
            WindowBounds? bounds = null;
            if (request.ContentLength > 0)
            {
                try
                {
                    bounds = await request.ReadFromJsonAsync<WindowBounds>();
                }
                catch (System.Text.Json.JsonException)
                {
                    // Bounds are optional.
                }
            }

            var session = await sessions.GetAsync(user.UserId);
            session.Update(layout => layout.Redock(panelId, bounds));
            return Results.NoContent();
        });

        // Last-chance save from the editor when a window closes with unsaved typing (fetch keepalive).
        // The custom header can't be sent cross-site without CORS, which keeps other sites from posting here.
        app.MapPost("/api/manuscript/{nodeId:guid}/content", (Guid nodeId, HttpRequest request, ManuscriptService manuscript, CancellationToken ct) =>
            LastChanceSaveAsync(request, body => manuscript.SaveContentAsync(nodeId, body, ct), ct));
        app.MapPost("/api/research/{researchId:guid}/content", (Guid researchId, HttpRequest request, ResearchService research, CancellationToken ct) =>
            LastChanceSaveAsync(request, body => research.SaveContentAsync(researchId, body, ct), ct));
        app.MapPost("/api/story/{elementId:guid}/content", (Guid elementId, HttpRequest request, StoryBibleService storyBible, CancellationToken ct) =>
            LastChanceSaveAsync(request, body => storyBible.SaveContentAsync(elementId, body, ct), ct));

        // PWA support so the cloud edition can be installed on iPhone/iPad (catalog 15.26).
        app.MapGet("/manifest.webmanifest", () => Results.Text(Manifest, "application/manifest+json"));
        app.MapGet("/service-worker.js", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-cache";
            return Results.Text(ServiceWorker, "text/javascript");
        });

        return app;
    }

    private static async Task<IResult> LastChanceSaveAsync(HttpRequest request, Func<ContentUpdate, Task> save, CancellationToken ct)
    {
        if (request.Headers["X-TF-Save"] != "1")
        {
            return Results.BadRequest();
        }

        var body = await request.ReadFromJsonAsync<ContentUpdate>(ct);
        if (body is null)
        {
            return Results.BadRequest();
        }

        try
        {
            await save(body);
            return Results.NoContent();
        }
        catch (NotFoundException)
        {
            return Results.NotFound();
        }
        catch (ForbiddenException)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (AppValidationException ex)
        {
            return Results.BadRequest(ex.Message);
        }
    }

    // The product name comes from the build-time AppInfo constant.
    private static readonly string Manifest = JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["name"] = AppInfo.Name,
        ["short_name"] = AppInfo.Name,
        ["description"] = "Plan, write and publish your books.",
        ["start_url"] = "/",
        ["scope"] = "/",
        ["display"] = "standalone",
        ["background_color"] = "#f6f5f2",
        ["theme_color"] = "#3b4a6b",
        ["icons"] = new object[]
        {
            new { src = "/_content/TomeFoundry.UI/icons/icon-192.png", sizes = "192x192", type = "image/png" },
            new { src = "/_content/TomeFoundry.UI/icons/icon-512.png", sizes = "512x512", type = "image/png" },
            new { src = "/_content/TomeFoundry.UI/icons/icon-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" },
        },
    });

    // Blazor Server needs a live connection to the server, so nothing is cached for offline use.
    // The worker exists so browsers treat the cloud edition as an installable app.
    private const string ServiceWorker = """
        self.addEventListener('install', () => self.skipWaiting());
        self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));
        """;
}
