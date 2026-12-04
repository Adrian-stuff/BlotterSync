using System.Globalization;
using BlotterSync.Audit;
using BlotterSync.Models;
using BlotterSync.Reporting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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
        if (month.Length != 7 || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var firstDay) ||
            firstDay.Year is 1 or 9999)
            return BadRequest("Specify a reporting month in YYYY-MM format (years 0002 through 9998).");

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
}
