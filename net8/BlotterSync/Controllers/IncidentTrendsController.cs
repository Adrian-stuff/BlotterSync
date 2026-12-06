using BlotterSync.Audit;
using BlotterSync.Models;
using BlotterSync.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BlotterSync.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/staff/incident-trends")]
public sealed class IncidentTrendsController(
    BlotterSyncContext db,
    ILogger<IncidentTrendsController> logger,
    IDbContextFactory<CloudBlotterSyncContext>? cloudFactory = null) : ControllerBase
{
    private static readonly TimeSpan PhilippineOffset = TimeSpan.FromHours(8);

    [HttpGet]
    [AuditOperation("Read", "IncidentTrends")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(CancellationToken ct, int days = 28, int? categoryId = null)
    {
        if (days is not (0 or 7 or 28 or 84))
            return BadRequest("Choose all dates or a reporting period of 7, 28, or 84 days.");

        if (cloudFactory is null)
            return await ReadTrends(db, days, categoryId, "operational", ct);

        try
        {
            await using var cloud = await cloudFactory.CreateDbContextAsync(ct);
            return await ReadTrends(cloud, days, categoryId, "cloud", ct);
        }
        catch (NpgsqlException error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Cloud incident trends could not load ({ExceptionType}).", error.GetType().Name);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                "Incident trends could not load from the cloud database. Try again shortly.");
        }
    }

    private async Task<IActionResult> ReadTrends(
        BlotterSyncContext source, int days, int? categoryId, string dataSource, CancellationToken ct)
    {
        var availableCategories = await source.Categories.AsNoTracking()
            .OrderBy(category => category.Name)
            .Select(category => new { Id = category.CategoryId, category.Name })
            .ToListAsync(ct);
        if (categoryId is { } requested && !availableCategories.Any(category => category.Id == requested))
            return BadRequest("Unknown incident category.");

        // Compare completed Philippine calendar days and use exclusive upper bounds.
        var end = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(PhilippineOffset).DateTime);
        var allDates = days == 0;
        var start = allDates ? (DateOnly?)null : end.AddDays(-days);
        var previousStart = start?.AddDays(-days);
        var beforeUtc = MidnightUtc(end);
        var records = source.BlotterRecords.AsNoTracking().Where(record =>
            record.IncidentDate < beforeUtc &&
            record.Status != BlotterRecord.ArchivedStatus);
        if (previousStart is { } from)
        {
            var fromUtc = MidnightUtc(from);
            records = records.Where(record => record.IncidentDate >= fromUtc);
        }
        if (categoryId is { } id)
            records = records.Where(record => record.CategoryId == id);

        var bucketDays = days == 7 ? 1 : 7;
        var counts = new Dictionary<DateOnly, int>();
        DateOnly? firstDate = null;
        var previousTotal = 0;
        var categoryNames = availableCategories.ToDictionary(category => category.Id, category => category.Name);
        var categories = new Dictionary<int, int>();
        var statuses = new Dictionary<string, int>(StringComparer.Ordinal);

        var rows = records.Select(record => new
        {
            record.IncidentDate,
            record.CategoryId,
            record.Status
        });
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
        {
            var date = DateOnly.FromDateTime(row.IncidentDate.Add(PhilippineOffset));
            if (start is { } currentStart && date < currentStart)
            {
                previousTotal++;
                continue;
            }

            if (firstDate is null || date < firstDate.Value)
                firstDate = date;
            var bucket = start is { } startDate
                ? startDate.AddDays((date.DayNumber - startDate.DayNumber) / bucketDays * bucketDays)
                : new DateOnly(date.Year, date.Month, 1);
            counts[bucket] = counts.GetValueOrDefault(bucket) + 1;
            categories[row.CategoryId] = categories.GetValueOrDefault(row.CategoryId) + 1;
            statuses[row.Status] = statuses.GetValueOrDefault(row.Status) + 1;
        }

        var bucketStart = allDates && firstDate is { } earliest
            ? new DateOnly(earliest.Year, earliest.Month, 1)
            : start;
        var buckets = new List<TrendBucket>();
        for (var cursor = bucketStart; cursor is { } day && day < end;)
        {
            var next = allDates ? day.AddMonths(1) : day.AddDays(bucketDays);
            var bucketEnd = next < end ? next : end;
            buckets.Add(new TrendBucket(day, bucketEnd.AddDays(-1), counts.GetValueOrDefault(day)));
            cursor = next;
        }

        return Ok(new
        {
            DataSource = dataSource,
            BucketUnit = allDates ? "month" : days == 7 ? "day" : "week",
            Current = new { Start = start ?? firstDate, End = end.AddDays(-1), Total = counts.Values.Sum() },
            Previous = previousStart is { } previous && start is { } current
                ? new { Start = previous, End = current.AddDays(-1), Total = previousTotal }
                : null,
            Buckets = buckets,
            AvailableCategories = availableCategories,
            Categories = categories.Select(entry => new
                {
                    Id = entry.Key,
                    Name = categoryNames.GetValueOrDefault(entry.Key, "Uncategorized"),
                    Count = entry.Value,
                })
                .OrderByDescending(entry => entry.Count).ThenBy(entry => entry.Name, StringComparer.Ordinal),
            Statuses = statuses.Select(entry => new { Name = entry.Key, Count = entry.Value })
                .OrderByDescending(entry => entry.Count).ThenBy(entry => entry.Name, StringComparer.Ordinal)
        });
    }

    private sealed record TrendBucket(DateOnly Start, DateOnly End, int Count);

    private static DateTime MidnightUtc(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), PhilippineOffset).UtcDateTime;
}
