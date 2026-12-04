using System.Data;
using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.PublicAnalytics;

internal sealed record WarehouseArea(string Id, string Label, double South, double West, double North, double East);
internal sealed record WarehousePeriod(string Id, string Label, DateTime StartsAtUtc, DateTime EndsAtUtc, int MinimumCount);
internal sealed record WarehouseIncidentFact(string PeriodId, string AreaId, int? PublishedCount);

internal sealed class IncidentWarehouse(DbContextOptions<IncidentWarehouse> options) : DbContext(options)
{
    public DbSet<WarehouseArea> AreaDimensions => Set<WarehouseArea>();
    public DbSet<WarehousePeriod> PeriodDimensions => Set<WarehousePeriod>();
    public DbSet<WarehouseIncidentFact> IncidentFacts => Set<WarehouseIncidentFact>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WarehouseIncidentFact>(entity =>
        {
            entity.HasKey(fact => new { fact.PeriodId, fact.AreaId });
            entity.HasOne<WarehousePeriod>().WithMany().HasForeignKey(fact => fact.PeriodId);
            entity.HasOne<WarehouseArea>().WithMany().HasForeignKey(fact => fact.AreaId);
        });
    }

    public async Task<bool> LoadAsync(BlotterSyncContext db, PublicAnalyticsPolicy policy,
        AnalyticsWindow window, CancellationToken ct)
    {
        await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var period = new WarehousePeriod(window.Id, window.Label, window.StartsAt.UtcDateTime,
                window.EndsAt.UtcDateTime, policy.MinimumCount);
            var existing = await PeriodDimensions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == period.Id, ct);
            if (existing != null && existing != period) return false;
            if (await PeriodDimensions.AnyAsync(row => row.Id != period.Id &&
                row.StartsAtUtc < period.EndsAtUtc && period.StartsAtUtc < row.EndsAtUtc, ct)) return false;

            var knownAreas = await AreaDimensions.AsNoTracking().ToDictionaryAsync(row => row.Id, ct);
            var planned = policy.Areas.Select(area => new WarehouseArea(area.Id, area.Label,
                area.South, area.West, area.North, area.East)).ToArray();
            if (planned.Any(area => knownAreas.TryGetValue(area.Id, out var known) && known != area)) return false;

            var cells = await VerifiedIncidentBuckets.ExtractAsync(db, policy, window, ct);
            if (existing == null) PeriodDimensions.Add(period);
            AreaDimensions.AddRange(planned.Where(area => !knownAreas.ContainsKey(area.Id)));
            await IncidentFacts.Where(fact => fact.PeriodId == period.Id).ExecuteDeleteAsync(ct);
            IncidentFacts.AddRange(cells.Select(cell => new WarehouseIncidentFact(period.Id, cell.AreaId, cell.Count)));
            await SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        finally
        {
            ChangeTracker.Clear();
        }
    }
}
