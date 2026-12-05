using Microsoft.EntityFrameworkCore;

namespace BlotterSync.PublicAnalytics;

internal sealed class PublishedAnalyticsPeriod
{
    public string Id { get; init; } = null!;
    public string Label { get; init; } = null!;
    public DateTime StartsAtUtc { get; init; }
    public DateTime EndsAtUtc { get; init; }
    public int MinimumCount { get; init; }
    public string AreasJson { get; init; } = null!;
    public string ReleasedCellsJson { get; init; } = null!;
}

internal sealed class PublicAnalyticsStore(DbContextOptions<PublicAnalyticsStore> options) : DbContext(options)
{
    public DbSet<PublishedAnalyticsPeriod> PublishedAnalyticsPeriods => Set<PublishedAnalyticsPeriod>();

    public async Task InitializeAsync()
    {
        await Database.EnsureCreatedAsync();
        await Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER IF NOT EXISTS PublishedAnalyticsPeriods_NoUpdate
            BEFORE UPDATE ON PublishedAnalyticsPeriods
            BEGIN SELECT RAISE(ABORT, 'Published analytics periods are immutable'); END;
            CREATE TRIGGER IF NOT EXISTS PublishedAnalyticsPeriods_NoDelete
            BEFORE DELETE ON PublishedAnalyticsPeriods
            BEGIN SELECT RAISE(ABORT, 'Published analytics periods are immutable'); END;
            CREATE TRIGGER IF NOT EXISTS PublishedAnalyticsPeriods_NoReplace
            BEFORE INSERT ON PublishedAnalyticsPeriods
            WHEN EXISTS (SELECT 1 FROM PublishedAnalyticsPeriods WHERE Id = NEW.Id)
            BEGIN SELECT RAISE(ABORT, 'Published analytics period already exists'); END;
            """);
    }
}
