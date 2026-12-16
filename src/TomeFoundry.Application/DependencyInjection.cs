using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Comments;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Goals;
using TomeFoundry.Application.Import;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Preferences;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Research;
using TomeFoundry.Application.Search;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Application.Styles;
using TomeFoundry.Application.Templates;
using TomeFoundry.Application.Versioning;
using TomeFoundry.Application.Workspace;

namespace TomeFoundry.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IProjectAuthorizer, ProjectAuthorizer>();
        services.AddScoped<WritingActivity>();
        services.AddScoped<MediaService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<WorkspaceLayoutStore>();
        services.AddScoped<ManuscriptService>();
        services.AddScoped<StyleService>();
        services.AddScoped<PreferencesService>();
        services.AddScoped<ResearchService>();
        services.AddScoped<ImportService>();
        services.AddScoped<ExportService>();
        services.AddScoped<StoryBibleService>();
        services.AddScoped<CommentService>();
        services.AddScoped<SnapshotService>();
        services.AddScoped<GoalsService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<SearchService>();
        services.AddSingleton<ISpeechToText, NotConfiguredSpeechToText>();
        return services;
    }
}
