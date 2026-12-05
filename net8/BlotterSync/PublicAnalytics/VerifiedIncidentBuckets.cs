using System.Data;
using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.PublicAnalytics;

internal sealed record ReleasedCell(string AreaId, int? Count)
{
    public static ReleasedCell FromCount(string areaId, int count, int minimum) =>
        new(areaId, count >= minimum ? count : null);
}

internal static class VerifiedIncidentBuckets
{
    public static async Task<ReleasedCell[]> ExtractAsync(BlotterSyncContext db,
        PublicAnalyticsPolicy policy, AnalyticsWindow window, CancellationToken ct)
    {
        var start = window.StartsAt.UtcDateTime;
        var end = window.EndsAt.UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var incidents = db.BlotterRecords.AsNoTracking().Where(record =>
            record.IncidentDate >= start && record.IncidentDate < end && record.Status != BlotterRecord.ArchivedStatus &&
            record.Details != null && record.Details.VerifiedAtUtc != null);
        var cells = new List<ReleasedCell>(policy.Areas.Length);
        foreach (var area in policy.Areas)
        {
            var count = await incidents.CountAsync(record =>
                record.Details!.Latitude >= area.South && record.Details.Latitude < area.North &&
                record.Details.Longitude >= area.West && record.Details.Longitude < area.East, ct);
            cells.Add(ReleasedCell.FromCount(area.Id, count, policy.MinimumCount));
        }
        await transaction.CommitAsync(ct);
        return cells.ToArray();
    }
}
