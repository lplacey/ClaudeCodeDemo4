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
    public ServiceProvider CreateServices(TestCurrentUser user, string storageRoot, TimeProvider? clock = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = ConnectionString,
                ["Storage:MediaRoot"] = System.IO.Path.Combine(storageRoot, "media"),
                ["Storage:IndexRoot"] = System.IO.Path.Combine(storageRoot, "index"),
                ["Storage:MaxUploadBytes"] = "1024",
                ["Backup:SettingsPath"] = System.IO.Path.Combine(storageRoot, "backup.json"),
                ["Backup:DefaultFolder"] = System.IO.Path.Combine(storageRoot, "backups"),
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddSingleton<ICurrentUser>(user);
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }

        return services.BuildServiceProvider();
    }
}

/// <summary>A clock the test moves by hand. Local time is UTC so calendar days are predictable.</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>
/// Shared plumbing for service tests: each call runs in its own DI scope (like a Blazor component through
/// ServiceRunner), optionally as another user.
/// </summary>
public abstract class ServiceTestBase : IDisposable
{
    protected readonly TestCurrentUser User = new();
    protected readonly TempFolder Storage = new();
    protected readonly ServiceProvider Services;

    protected ServiceTestBase(LocalDbFixture database, TimeProvider? clock = null) =>
        Services = database.CreateServices(User, Storage.Path, clock);

    public void Dispose()
    {
        Services.Dispose();
        Storage.Dispose();
        GC.SuppressFinalize(this);
    }

    protected async Task<T> Run<TService, T>(Func<TService, Task<T>> work, Guid? asUser = null) where TService : notnull
    {
        var previous = User.UserId;
        User.UserId = asUser ?? previous;
        try
        {
            using var scope = Services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<TService>());
        }
        finally
        {
            User.UserId = previous;
        }
    }

    protected Task Run<TService>(Func<TService, Task> work, Guid? asUser = null) where TService : notnull =>
        Run<TService, int>(async s => { await work(s); return 0; }, asUser);

    protected Task<Guid> NewProjectAsync(string title = "Novel") =>
        Run<TomeFoundry.Application.Projects.ProjectService, Guid>(s => s.CreateAsync(new TomeFoundry.Application.Projects.ProjectInput { Title = title }));

    protected Task<TomeFoundry.Application.Manuscript.ManuscriptTree> TreeAsync(Guid projectId) =>
        Run<TomeFoundry.Application.Manuscript.ManuscriptService, TomeFoundry.Application.Manuscript.ManuscriptTree>(s => s.GetTreeAsync(projectId));

    /// <summary>Shares the project and adds another user with the given role; returns that user's id.</summary>
    protected async Task<Guid> AddMemberAsync(Guid projectId, TomeFoundry.Domain.Projects.ProjectRole role)
    {
        var member = Guid.NewGuid();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        db.ProjectMembers.Add(new TomeFoundry.Domain.Projects.ProjectMember { ProjectId = projectId, UserId = member, Role = role });
        (await db.Projects.SingleAsync(p => p.Id == projectId)).Visibility = TomeFoundry.Domain.Projects.ProjectVisibility.Shared;
        await db.SaveChangesAsync();
        return member;
    }

    protected async Task<T> DbAsync<T>(Func<TomeFoundryDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>());
    }

    protected static string Doc(string text) =>
        $$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"{{text}}"}]}]}""";

    protected static TomeFoundry.Application.Manuscript.ContentUpdate Content(string text) => new(Doc(text), text);
}
