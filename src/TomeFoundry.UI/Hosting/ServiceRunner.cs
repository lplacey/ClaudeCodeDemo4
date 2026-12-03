using Microsoft.Extensions.DependencyInjection;

namespace TomeFoundry.UI.Hosting;

/// <summary>
/// Runs an application service in its own DI scope. A Blazor Server circuit lives for as long as the window is open,
/// so components use this instead of holding one DbContext for the whole circuit.
/// </summary>
public sealed class ServiceRunner(IServiceScopeFactory scopeFactory)
{
    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, Task<TResult>> work) where TService : notnull
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public async Task RunAsync<TService>(Func<TService, Task> work) where TService : notnull
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
