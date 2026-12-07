using System.Globalization;
using BlotterSync.Audit;
using BlotterSync.Models;
using BlotterSync.Reporting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BlotterSync.Controllers;

[ApiController]
[Authorize(Policy = "StaffAccount", Roles = "Admin")]
[Route("api/staff/reports/monthly-incidents")]
public sealed class MonthlyIncidentReportController(BlotterSyncContext db) : ControllerBase
{
    [HttpGet("{month}.pdf")]
    [AuditOperation("Export", "MonthlyIncidentReport", "month")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Download(string month, CancellationToken ct)
    {
        if (!TryReadMonth(month, out var firstDay))
            return InvalidMonth();

        var manila = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
        var start = TimeZoneInfo.ConvertTimeToUtc(firstDay.ToDateTime(TimeOnly.MinValue), manila);
        var end = TimeZoneInfo.ConvertTimeToUtc(firstDay.AddMonths(1).ToDateTime(TimeOnly.MinValue), manila);
        var dates = await db.BlotterRecords.AsNoTracking()
            .Where(record => record.IncidentDate >= start && record.IncidentDate < end &&
                record.Status != BlotterRecord.ArchivedStatus && record.Details != null &&
                record.Details.VerifiedAtUtc != null)
            .Select(record => record.IncidentDate)
            .ToListAsync(ct);

        var dailyCounts = new int[DateTime.DaysInMonth(firstDay.Year, firstDay.Month)];
        foreach (var date in dates)
            dailyCounts[TimeZoneInfo.ConvertTimeFromUtc(date, manila).Day - 1]++;

        return File(MonthlyIncidentPdf.Render(firstDay, dailyCounts), "application/pdf",
            $"Malanday_IncidentStatistics_{month}_Draft.pdf");
    }

    [HttpGet("linked/{month}.pdf")]
    [AuditOperation("Export", "LinkedMonthlyIncidentReport", "month")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DownloadLinked(string month, [FromServices] IConfiguration configuration, CancellationToken ct)
    {
        if (!TryReadMonth(month, out var firstDay))
            return InvalidMonth();

        var connectionString = configuration.GetConnectionString("AdminIncidentDensity");
        if (string.IsNullOrWhiteSpace(connectionString))
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "The Supabase incident report is not configured.");

        var dailyCounts = new int[DateTime.DaysInMonth(firstDay.Year, firstDay.Month)];
        var mappedCounts = new int[dailyCounts.Length];
        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("""
                SELECT incident_day, SUM(incident_count)::integer,
                    COALESCE(SUM(incident_count) FILTER (WHERE latitude IS NOT NULL), 0)::integer
                FROM blottersync_private.admin_incident_density_daily
                WHERE incident_day >= @start AND incident_day < @end
                GROUP BY incident_day
                """, connection);
            command.Parameters.AddWithValue("start", firstDay);
            command.Parameters.AddWithValue("end", firstDay.AddMonths(1));
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var day = reader.GetFieldValue<DateOnly>(0).Day - 1;
                dailyCounts[day] = reader.GetInt32(1);
                mappedCounts[day] = reader.GetInt32(2);
            }
        }
        catch (NpgsqlException) when (!ct.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Supabase incident statistics are temporarily unavailable.");
        }

        return File(MonthlyIncidentPdf.Render(firstDay, dailyCounts, mappedCounts), "application/pdf",
            $"Malanday_IncidentStatistics_{month}_Supabase_Draft.pdf");
    }

    private static bool TryReadMonth(string month, out DateOnly firstDay) =>
        DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out firstDay) && firstDay.Year is > 1 and < 9999;

    private BadRequestObjectResult InvalidMonth() =>
        BadRequest("Specify a reporting month in YYYY-MM format (years 0002 through 9998).");
}
