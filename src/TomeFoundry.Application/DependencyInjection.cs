using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Import;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Preferences;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Research;
using TomeFoundry.Application.Styles;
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
        services.AddScoped<ManuscriptService>();
        services.AddScoped<StyleService>();
        services.AddScoped<PreferencesService>();
        services.AddScoped<ResearchService>();
        services.AddScoped<ImportService>();
        services.AddScoped<ExportService>();
        services.AddSingleton<ISpeechToText, NotConfiguredSpeechToText>();
        return services;
    }
}
