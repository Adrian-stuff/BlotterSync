using System.Data;
using System.Text.Json;
using BlotterSync.Audit;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.PublicAnalytics;

[ApiController]
public sealed class PublicAnalyticsController : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("api/public/incident-analytics")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var policy = HttpContext.RequestServices.GetRequiredService<PublicAnalyticsPolicy>();
        if (!policy.Enabled) return NotFound();
        if (policy.Demo) return Ok(DemoFeed(policy));

        var store = HttpContext.RequestServices.GetRequiredService<PublicAnalyticsStore>();
        var areasJson = JsonSerializer.Serialize(policy.Areas);
        var releases = await store.PublishedAnalyticsPeriods.AsNoTracking()
            .Where(row => row.AreasJson == areasJson && row.MinimumCount == policy.MinimumCount)
            .OrderByDescending(row => row.StartsAtUtc).Take(24).ToListAsync(ct);
        if (releases.Count == 0) return NotFound();

        // The public endpoint reads only released aggregates and never accesses the incident store.
        return Ok(new AnalyticsFeed(false, policy.MinimumCount, policy.Areas, releases.AsEnumerable().Reverse()
            .Select(row => new ReleasedPeriod(row.Id, row.Label,
                DateTime.SpecifyKind(row.StartsAtUtc, DateTimeKind.Utc),
                DateTime.SpecifyKind(row.EndsAtUtc, DateTimeKind.Utc),
                JsonSerializer.Deserialize<ReleasedCell[]>(row.ReleasedCellsJson)!)).ToArray()));
    }

    [Authorize(Roles = "Admin")]
    [AuditOperation("Publish", "PublicIncidentAnalytics")]
    [HttpPost("api/staff/incident-analytics/{periodId}/publish")]
    public async Task<IActionResult> Publish(string periodId, [FromServices] BlotterSyncContext db, CancellationToken ct)
    {
        var policy = HttpContext.RequestServices.GetRequiredService<PublicAnalyticsPolicy>();
        if (!policy.Enabled || policy.Demo) return Conflict("A live reporting policy has not been approved.");

        var window = policy.Periods.SingleOrDefault(period => period.Id == periodId);
        if (window == null) return NotFound();
        if (window.EndsAt > DateTimeOffset.UtcNow) return Conflict("The reporting period is still open.");

        var store = HttpContext.RequestServices.GetRequiredService<PublicAnalyticsStore>();
        var starts = window.StartsAt.UtcDateTime;
        var ends = window.EndsAt.UtcDateTime;
        var areasJson = JsonSerializer.Serialize(policy.Areas);
        await using var releaseTransaction = await store.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var existing = await store.PublishedAnalyticsPeriods.AsNoTracking().SingleOrDefaultAsync(row => row.Id == periodId, ct);
        if (existing != null)
        {
            return existing.StartsAtUtc == starts && existing.EndsAtUtc == ends && existing.Label == window.Label &&
                existing.AreasJson == areasJson && existing.MinimumCount == policy.MinimumCount
                ? Ok(new { periodId }) : Conflict("A released period cannot be replaced.");
        }

        if (await store.PublishedAnalyticsPeriods.AnyAsync(row => row.AreasJson != areasJson ||
            row.MinimumCount != policy.MinimumCount || (row.StartsAtUtc < ends && starts < row.EndsAtUtc), ct))
        {
            return Conflict("The publication policy conflicts with an existing release.");
        }

        var cells = await VerifiedIncidentBuckets.ExtractAsync(db, policy, window, ct);

        store.PublishedAnalyticsPeriods.Add(new PublishedAnalyticsPeriod
        {
            Id = periodId,
            Label = window.Label,
            StartsAtUtc = starts,
            EndsAtUtc = ends,
            MinimumCount = policy.MinimumCount,
            AreasJson = areasJson,
            ReleasedCellsJson = JsonSerializer.Serialize(cells)
        });
        await store.SaveChangesAsync(ct);
        await releaseTransaction.CommitAsync(ct);
        return StatusCode(StatusCodes.Status201Created, new { periodId });
    }

    private static AnalyticsFeed DemoFeed(PublicAnalyticsPolicy policy)
    {
        int[][] syntheticCounts = [[6, 2], [8, 5], [4, 7]];
        return new AnalyticsFeed(true, policy.MinimumCount, policy.Areas, policy.Periods.Select((period, index) =>
            new ReleasedPeriod(period.Id, period.Label, period.StartsAt.UtcDateTime, period.EndsAt.UtcDateTime,
                policy.Areas.Select((area, column) =>
                    ReleasedCell.FromCount(area.Id, syntheticCounts[index][column], policy.MinimumCount)).ToArray())).ToArray());
    }

    private sealed record AnalyticsFeed(bool Demo, int MinimumCount, AnalyticsArea[] Areas, ReleasedPeriod[] Periods);
    private sealed record ReleasedPeriod(string Id, string Label, DateTime StartsAtUtc, DateTime EndsAtUtc, ReleasedCell[] Cells);
}
