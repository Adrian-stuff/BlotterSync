using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BlotterSync.Sync;

/// <summary>
/// Keeps `dotnet ef migrations` targeting Supabase (PostgreSQL). At runtime the app
/// resolves BlotterSyncContext to the local SQLite store instead.
/// </summary>
public class DesignTimeContextFactory : IDesignTimeDbContextFactory<BlotterSyncContext>
{
    public BlotterSyncContext CreateDbContext(string[] args)
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        var connection = Environment.GetEnvironmentVariable("BLOTTERSYNC_MIGRATION_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new InvalidOperationException("Set BLOTTERSYNC_MIGRATION_CONNECTION for PostgreSQL migration tooling.");
        }

        var options = new DbContextOptionsBuilder<BlotterSyncContext>()
            .UseNpgsql(DatabaseConnection.FormatNpgsqlConnectionString(connection))
            .Options;

        return new BlotterSyncContext(options);
    }
}
