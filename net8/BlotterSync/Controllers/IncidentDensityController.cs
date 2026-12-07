using System.Security.Claims;
using BlotterSync.Audit;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BlotterSync.Controllers;

[ApiController]
[Authorize(Policy = "BlotterStaff")]
[Route("api/staff/incident-density")]
public sealed class IncidentDensityController(BlotterSyncContext db, IConfiguration configuration) : ControllerBase
{
    private static readonly TimeSpan FieldOffset = TimeSpan.FromHours(8);

    [HttpGet]
    [AuditOperation("Read", "IncidentDensity")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(DateOnly from, DateOnly through, CancellationToken ct, int? categoryId = null)
    {
        if (!ValidRange(from, through))
            return BadRequest("Specify an inclusive date range of 1 to 93 days.");
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), FieldOffset).UtcDateTime;
        var end = new DateTimeOffset(through.AddDays(1).ToDateTime(TimeOnly.MinValue), FieldOffset).UtcDateTime;
        var admin = User.IsInRole("Admin");
        var officer = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var records = await db.BlotterRecords.AsNoTracking()
            .Where(r => (admin || r.DeskOfficerId == officer) && r.Status != BlotterRecord.ArchivedStatus &&
                (categoryId == null || r.CategoryId == categoryId) &&
                r.IncidentDate >= start && r.IncidentDate < end && r.Details != null && r.Details.VerifiedAtUtc != null)
            .Select(r => new { r.RecordId, r.IncidentDate }).ToListAsync(ct);

        var hours = new int[24];
        foreach (var record in records)
            hours[(record.IncidentDate + FieldOffset).Hour]++;
        var connectionString = configuration.GetConnectionString("StaffAnalytics");
        var cells = new List<DensityCell>();
        var spatialStatus = string.IsNullOrWhiteSpace(connectionString) ? "NotConfigured" : "Available";
        if (spatialStatus == "Available" && records.Count > 0)
        {
            try
            {
                cells = await ReadDensityAsync(connectionString!, records.Select(r => r.RecordId).ToArray(), ct);
            }
            catch (NpgsqlException)
            {
                spatialStatus = "Unavailable";
            }
        }

        return Ok(new
        {
            filters = new { from, through, timeZone = "Asia/Manila (UTC+08:00)",
                scope = admin ? "All assignments" : "Assigned to you", incidents = "Verified, unarchived" },
            coverage = new { matchingIncidents = records.Count,
                mappedIncidents = spatialStatus == "Available" ? (int?)cells.Sum(c => c.Count) : null, spatialStatus },
            hours = hours.Select((count, hour) => new { hour, count }),
            peakHours = records.Count == 0 ? [] : Enumerable.Range(0, 24).Where(hour => hours[hour] == hours.Max()).ToArray(),
            cells
        });
    }

    [HttpGet("linked")]
    [Authorize(Roles = "Admin")]
    [AuditOperation("Read", "LinkedIncidentDensity")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetLinked(DateOnly from, DateOnly through, CancellationToken ct, int? categoryId = null)
    {
        if (!ValidRange(from, through))
            return BadRequest("Specify an inclusive date range of 1 to 93 days.");

        var connectionString = configuration.GetConnectionString("AdminIncidentDensity");
        if (string.IsNullOrWhiteSpace(connectionString))
            return Ok(LinkedCoverage("NotConfigured"));

        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("""
                SELECT latitude, longitude, SUM(incident_count)::integer
                FROM blottersync_private.admin_incident_density_daily
                WHERE incident_day BETWEEN @from AND @through
                    AND (@category IS NULL OR category_id = @category)
                GROUP BY latitude, longitude
                """, connection);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("through", through);
            command.Parameters.Add("category", NpgsqlTypes.NpgsqlDbType.Integer).Value =
                (object?)categoryId ?? DBNull.Value;
            await using var reader = await command.ExecuteReaderAsync(ct);
            var cells = new List<DensityCell>();
            var matching = 0;
            while (await reader.ReadAsync(ct))
            {
                var count = reader.GetInt32(2);
                matching += count;
                if (!reader.IsDBNull(0))
                    cells.Add(new DensityCell(reader.GetDouble(0), reader.GetDouble(1), count));
            }
            return Ok(LinkedCoverage("Available", matching, cells));
        }
        catch (NpgsqlException) when (!ct.IsCancellationRequested)
        {
            return Ok(LinkedCoverage("Unavailable"));
        }
    }

    private static bool ValidRange(DateOnly from, DateOnly through) =>
        from > DateOnly.MinValue && through < DateOnly.MaxValue && through >= from &&
        through.DayNumber - from.DayNumber < 93;

    private static object LinkedCoverage(string spatialStatus, int? matching = null, List<DensityCell>? cells = null) => new
    {
        coverage = new { matchingIncidents = matching, mappedIncidents = cells?.Sum(c => c.Count), spatialStatus },
        cells = cells ?? [],
    };

    internal static async Task<List<DensityCell>> ReadDensityAsync(string connectionString, int[] ids, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var schema = new NpgsqlCommand("""
            SELECT pg_catalog.set_config('search_path', 'pg_catalog,' || quote_ident(n.nspname), true)
            FROM pg_catalog.pg_extension e JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace
            WHERE e.extname = 'postgis'
            """, connection, transaction);
        await schema.ExecuteScalarAsync(ct);

        await using var command = new NpgsqlCommand("""
            WITH points AS (
                SELECT ST_SnapToGrid("Point", 0.005) AS cell
                FROM blottersync_private."SpatialCoordinates"
                WHERE "RecordId" = ANY (@ids)
            )
            SELECT ST_Y(cell), ST_X(cell), COUNT(*)::integer
            FROM points GROUP BY cell ORDER BY 1, 2
            """, connection, transaction);
        command.Parameters.AddWithValue("ids", ids);
        var cells = new List<DensityCell>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            cells.Add(new DensityCell(reader.GetDouble(0), reader.GetDouble(1), reader.GetInt32(2)));
        return cells;
    }

    internal sealed record DensityCell(double Latitude, double Longitude, int Count);
}
