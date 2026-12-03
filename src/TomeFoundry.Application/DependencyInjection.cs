using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Workspace;

namespace TomeFoundry.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IProjectAuthorizer, ProjectAuthorizer>();
        services.AddScoped<MediaService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<WorkspaceLayoutStore>();
        services.AddSingleton<ISpeechToText, NotConfiguredSpeechToText>();
        return services;
    }
}
