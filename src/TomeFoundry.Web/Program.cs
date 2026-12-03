using TomeFoundry.UI;
using TomeFoundry.UI.Hosting;

// Cloud / Docker host. Everything except process startup lives in TomeFoundry.UI.AppHost,
// which the Desktop host shares.
if (args.Contains(HealthCheckCommand.Argument))
{
    return await HealthCheckCommand.RunAsync();
}

var app = AppHost.Build(args);
await AppHost.InitializeAsync(app);
await app.RunAsync();
return 0;
