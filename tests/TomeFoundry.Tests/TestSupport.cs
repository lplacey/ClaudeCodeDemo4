using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using TomeFoundry.Application;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Infrastructure;
using TomeFoundry.Infrastructure.Persistence;

namespace TomeFoundry.Tests;

/// <summary>A switchable current user so tests can act as different people.</summary>
public sealed class TestCurrentUser : ICurrentUser
{
    public Guid UserId { get; set; } = Guid.NewGuid();

    public string DisplayName => "Test user";
}

/// <summary>A temporary folder deleted at the end of the test.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tomefoundry-tests", Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort; the OS temp cleanup removes leftovers.
        }
    }
}

/// <summary>
/// Creates a uniquely named LocalDB database, applies the real migrations, and drops it afterwards.
/// One database per test class (xUnit class fixture).
/// </summary>
public sealed class LocalDbFixture : IAsyncLifetime
{
    public string DatabaseName { get; } = $"TomeFoundry_Tests_{Guid.NewGuid():N}";

    public string ConnectionString =>
        $@"Server=(localdb)\MSSQLLocalDB;Database={DatabaseName};Integrated Security=true;TrustServerCertificate=true";

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<TomeFoundryDbContext>().UseSqlServer(ConnectionString).Options;
        await using var db = new TomeFoundryDbContext(options);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        var options = new DbContextOptionsBuilder<TomeFoundryDbContext>().UseSqlServer(ConnectionString).Options;
        await using var db = new TomeFoundryDbContext(options);
        await db.Database.EnsureDeletedAsync();
    }

    /// <summary>Builds the real application and infrastructure services against this database and temp storage.</summary>
    public ServiceProvider CreateServices(TestCurrentUser user, string storageRoot)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = ConnectionString,
                ["Storage:MediaRoot"] = System.IO.Path.Combine(storageRoot, "media"),
                ["Storage:IndexRoot"] = System.IO.Path.Combine(storageRoot, "index"),
                ["Storage:MaxUploadBytes"] = "1024",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddSingleton<ICurrentUser>(user);
        return services.BuildServiceProvider();
    }
}
