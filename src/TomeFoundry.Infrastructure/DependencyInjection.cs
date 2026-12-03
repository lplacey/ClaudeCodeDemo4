using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Search;
using TomeFoundry.Infrastructure.Files;
using TomeFoundry.Infrastructure.Identity;
using TomeFoundry.Infrastructure.Persistence;
using TomeFoundry.Infrastructure.Search;

namespace TomeFoundry.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
        }

        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.Section));

        services.AddDbContext<TomeFoundryDbContext>(options => options.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsAssembly(typeof(TomeFoundryDbContext).Assembly.FullName);
            sql.EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null);
        }));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<TomeFoundryDbContext>());

        services.AddSingleton<ICurrentUser, PlaceholderCurrentUser>();
        services.AddSingleton<IFileStore, LocalFileStore>();
        services.AddSingleton<LuceneSearchIndex>();
        services.AddSingleton<ISearchIndex>(sp => sp.GetRequiredService<LuceneSearchIndex>());
        return services;
    }
}
