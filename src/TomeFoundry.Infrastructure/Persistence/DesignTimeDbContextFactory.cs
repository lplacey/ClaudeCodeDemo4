using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TomeFoundry.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef` to create migrations; the connection string is never used to run them.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<TomeFoundryDbContext>
{
    public TomeFoundryDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<TomeFoundryDbContext>()
            .UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database=TomeFoundry_Design;Integrated Security=true;TrustServerCertificate=true")
            .Options;
        return new TomeFoundryDbContext(options);
    }
}
