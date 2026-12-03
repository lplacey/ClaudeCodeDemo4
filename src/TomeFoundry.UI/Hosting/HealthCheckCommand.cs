namespace TomeFoundry.UI.Hosting;

/// <summary>
/// `dotnet TomeFoundry.Web.dll --health-check` for the container HEALTHCHECK: the aspnet runtime image has no curl or wget.
/// Returns 0 when /healthz answers 200.
/// </summary>
public static class HealthCheckCommand
{
    public const string Argument = "--health-check";

    public static async Task<int> RunAsync()
    {
        var ports = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS");
        var port = ports?.Split([';', ','], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "8080";
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await client.GetAsync($"http://127.0.0.1:{port}/healthz");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception)
        {
            return 1;
        }
    }
}
