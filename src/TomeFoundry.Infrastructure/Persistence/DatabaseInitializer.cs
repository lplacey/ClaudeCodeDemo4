using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TomeFoundry.Application.Search;
using TomeFoundry.Infrastructure.Search;

namespace TomeFoundry.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    /// <summary>
    /// Applies migrations (creating the database on first run) and rebuilds the search index if it is empty.
    /// Retries the first connection because the SQL Server container can take a while to accept logins.
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer));

        const int maxAttempts = 12;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                break;
            }
            catch (SqlException ex) when (attempt < maxAttempts)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}/{Max}): {Message}", attempt, maxAttempts, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }

        var index = scope.ServiceProvider.GetRequiredService<LuceneSearchIndex>();
        if (index.IsEmpty)
        {
            var projects = await db.Projects.AsNoTracking().ToListAsync(cancellationToken);
            foreach (var p in projects)
            {
                index.Upsert(new SearchDocument(p.Id, p.Id, "project", p.Title,
                    string.Join('\n', new[] { p.Genre, p.Author, p.Description }.Where(s => !string.IsNullOrWhiteSpace(s)))));
            }

            if (projects.Count > 0)
            {
                logger.LogInformation("Rebuilt search index for {Count} projects.", projects.Count);
            }
        }
    }
}
