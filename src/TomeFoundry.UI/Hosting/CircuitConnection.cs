using Microsoft.AspNetCore.Components.Server.Circuits;

namespace TomeFoundry.UI.Hosting;

/// <summary>
/// Tracks whether this window's Blazor circuit is connected. A window that has closed keeps its circuit for a
/// while; it should ignore shared-session broadcasts (for example "open this document") instead of trying to
/// navigate a page that no longer exists.
/// </summary>
public sealed class CircuitConnection : CircuitHandler
{
    public bool IsConnected { get; private set; } = true;

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        IsConnected = false;
        return Task.CompletedTask;
    }
}
