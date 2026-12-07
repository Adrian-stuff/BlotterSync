using System.Security.Claims;
using System.Text;
using System.Text.Json;
using BlotterSync.Controllers;
using BlotterSync.Models;
using BlotterSync.Reporting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BlotterSync.Tests;

public class IncidentDensityTests
{
    [Fact]
    public async Task MonthlyPdfCountsVerifiedIncidentsAcrossManilaMonthBoundaries()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new BlotterSyncContext(new DbContextOptionsBuilder<BlotterSyncContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Categories.Add(new Category { CategoryId = 1, Name = "Synthetic", SeverityLevel = 1 });
        db.Officers.Add(new Officer { OfficerId = 1, Username = "report-fixture", BadgeNumber = "RF",
            FirstName = "Synthetic", LastName = "Officer", Role = "Officer", PasswordHash = "fixture" });
        var start = new DateTime(2026, 1, 31, 16, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 2, 28, 16, 0, 0, DateTimeKind.Utc);
        db.BlotterRecords.AddRange(
            Create(1, 1, start.AddSeconds(-1)),
            Create(2, 1, start),
            Create(3, 1, start.AddMinutes(10)),
            Create(4, 1, end.AddSeconds(-1)),
            Create(5, 1, end),
            Create(6, 1, start, verified: false),
            Create(7, 1, start, archived: true));
        await db.SaveChangesAsync();
        var controller = new MonthlyIncidentReportController(db);

        var result = Assert.IsType<FileContentResult>(await controller.Download("2026-02", default));
        Assert.Equal("application/pdf", result.ContentType);
        Assert.Equal("Malanday_IncidentStatistics_2026-02_Draft.pdf", result.FileDownloadName);
        var contents = Encoding.ASCII.GetString(result.FileContents);
        Assert.StartsWith("%PDF-", contents);
        Assert.Contains("(DRAFT FORMAT)", contents);
        Assert.Contains("470 689 Td (3)", contents);
        Assert.Contains("(01 Feb 2026) Tj ET\nBT /F1 10 Tf 470 600 Td (2)", contents);
        Assert.Contains("(28 Feb 2026) Tj ET\nBT /F1 10 Tf 470 168 Td (1)", contents);
        Assert.DoesNotContain("S-2", contents);
        Assert.DoesNotContain("Synthetic", contents);

        var empty = Assert.IsType<FileContentResult>(await controller.Download("2026-07", default));
        var emptyContents = Encoding.ASCII.GetString(empty.FileContents);
        Assert.Contains("470 689 Td (0)", emptyContents);
        Assert.Contains("(No verified incidents for this month.)", emptyContents);
        Assert.Contains("(31 Jul 2026)", emptyContents);
        Assert.IsType<BadRequestObjectResult>(await controller.Download("2026-13", default));
        var unavailable = Assert.IsType<ObjectResult>(await controller.DownloadLinked("2026-02",
            new ConfigurationBuilder().Build(), default));
        Assert.Equal(503, unavailable.StatusCode);
    }

    [Fact]
    public void LinkedMonthlyPdfIncludesBothTotalsAndDailyMappedCounts()
    {
        var incidents = new int[30];
        var mapped = new int[30];
        incidents[0] = 6;
        incidents[29] = 10;
        mapped[0] = 2;
        mapped[29] = 7;
        var contents = Encoding.ASCII.GetString(MonthlyIncidentPdf.Render(new DateOnly(2026, 11, 1), incidents, mapped));
        Assert.Contains("292 689 Td (16)", contents);
        Assert.Contains("470 689 Td (9)", contents);
        Assert.Contains("292 136 Td (10)", contents);
        Assert.Contains("470 136 Td (7)", contents);
        Assert.Contains("Source: Supabase PostGIS", contents);
    }

    [Fact]
    public async Task FiltersUseLocalCalendarAndAssignedAccess()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new BlotterSyncContext(new DbContextOptionsBuilder<BlotterSyncContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Categories.Add(new Category { CategoryId = 1, Name = "Synthetic", SeverityLevel = 1 });
        foreach (var id in new[] { 1, 2 })
            db.Officers.Add(new Officer { OfficerId = id, Username = $"synthetic{id}", BadgeNumber = $"B{id}",
                FirstName = "Synthetic", LastName = "Officer", Role = "Officer", PasswordHash = "fixture" });
        db.BlotterRecords.AddRange(
            Create(1, 1, new DateTime(2026, 1, 1, 16, 0, 0)),
            Create(2, 1, new DateTime(2026, 1, 2, 1, 0, 0)),
            Create(3, 2, new DateTime(2026, 1, 2, 1, 30, 0)),
            Create(4, 1, new DateTime(2026, 1, 1, 15, 59, 59)),
            Create(5, 1, new DateTime(2026, 1, 2, 16, 0, 0)),
            Create(6, 1, new DateTime(2026, 1, 2, 1, 0, 0), verified: false),
            Create(7, 1, new DateTime(2026, 1, 2, 1, 0, 0), archived: true));
        await db.SaveChangesAsync();
        var controller = new IncidentDensityController(db, new ConfigurationBuilder().Build());
        var day = new DateOnly(2026, 1, 2);

        async Task<JsonElement> Read(string role)
        {
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Role, role)], "fixture"))
            } };
            return JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await controller.Get(day, day, default)).Value);
        }

        var officer = await Read("Officer");
        Assert.Equal(2, officer.GetProperty("coverage").GetProperty("matchingIncidents").GetInt32());
        Assert.Equal(new[] { 0, 9 }, officer.GetProperty("peakHours").EnumerateArray().Select(h => h.GetInt32()));
        Assert.Equal(JsonValueKind.Null, officer.GetProperty("coverage").GetProperty("mappedIncidents").ValueKind);
        var admin = await Read("Admin");
        Assert.Equal(3, admin.GetProperty("coverage").GetProperty("matchingIncidents").GetInt32());
        Assert.Equal(2, admin.GetProperty("hours")[9].GetProperty("count").GetInt32());
        Assert.IsType<BadRequestObjectResult>(await controller.Get(day, day.AddDays(-1), default));
        Assert.Contains(typeof(IncidentDensityController).GetCustomAttributes(typeof(AuthorizeAttribute), true),
            attribute => ((AuthorizeAttribute)attribute).Policy == "BlotterStaff");
    }

    private static BlotterRecord Create(int id, int officer, DateTime date, bool verified = true, bool archived = false) =>
        new() { RecordId = id, DeskOfficerId = officer, CategoryId = 1, TrackingNumber = $"S-{id}",
            IncidentDate = date, Narrative = "Synthetic", Location = "Synthetic",
            Status = archived ? BlotterRecord.ArchivedStatus : "Pending",
            Details = new BlotterRecordDetails { VerifiedAtUtc = verified ? date : null } };
}
