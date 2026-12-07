using BlotterSync.Audit;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using BlotterSync.Controllers;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using static BlotterSync.DTOs.BlotterRecordDTOs;

namespace BlotterSync.ResidentIntake;

[ApiController]
[Route("api/staff/incident-intake")]
[Authorize(Roles = "Admin")]
public sealed class StaffIncidentIntakeController(ResidentIntakeDbContext intake, BlotterSyncContext blotters, BlotterRecordStorage storage) : ControllerBase
{
    private int OfficerId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [AuditOperation("Read", "IntakeReport")]
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct, bool includeReviewed = false,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 100)] int limit = 25)
    {
        var query = intake.ResidentIncidentReports.AsNoTracking();
        if (!includeReviewed)
        {
            query = query.Where(report => report.Review == null);
        }

        var reports = await query.OrderByDescending(report => report.SubmittedAtUtc).ThenBy(report => report.Id)
            .Skip(offset).Take(limit)
            .Select(report => new
            {
                reportId = report.Id,
                IncidentDateUtc = DateTime.SpecifyKind(report.IncidentDateUtc, DateTimeKind.Utc),
                SubmittedAtUtc = DateTime.SpecifyKind(report.SubmittedAtUtc, DateTimeKind.Utc),
                report.Location,
                status = report.Review == null ? "Submitted" : report.Review.Decision
            })
            .ToListAsync(ct);
        var numbers = reports.Where(r => r.status == ResidentIntakeReview.Approved)
            .ToDictionary(r => TrackingNumber(r.reportId), r => r.reportId);
        var converted = numbers.Count == 0 ? [] : (await blotters.BlotterRecords.AsNoTracking()
            .Where(r => numbers.Keys.Contains(r.TrackingNumber))
            .Select(r => r.TrackingNumber)
            .ToListAsync(ct)).ToHashSet();
        return Ok(reports.Select(r => new
        {
            r.reportId,
            r.IncidentDateUtc,
            r.SubmittedAtUtc,
            r.Location,
            status = converted.Contains(TrackingNumber(r.reportId)) ? "Converted" : r.status,
            trackingNumber = converted.Contains(TrackingNumber(r.reportId)) ? TrackingNumber(r.reportId) : null
        }));
    }

    [AuditOperation("Read", "IntakeReport", "id")]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var report = await intake.ResidentIncidentReports.AsNoTracking().Include(r => r.Review)
            .SingleOrDefaultAsync(r => r.Id == id, ct);
        if (report == null)
        {
            return NotFound();
        }

        var trackingNumber = TrackingNumber(id);
        var formalRecordId = await blotters.BlotterRecords.AsNoTracking()
            .Where(r => r.TrackingNumber == trackingNumber)
            .Select(r => (int?)r.RecordId)
            .SingleOrDefaultAsync(ct);
        return Ok(new
        {
            reportId = report.Id,
            IncidentDateUtc = DateTime.SpecifyKind(report.IncidentDateUtc, DateTimeKind.Utc),
            SubmittedAtUtc = DateTime.SpecifyKind(report.SubmittedAtUtc, DateTimeKind.Utc),
            report.Location,
            report.Narrative,
            status = formalRecordId != null ? "Converted" : report.Review?.Decision ?? "Submitted",
            report.Review,
            formalRecordId,
            trackingNumber = formalRecordId != null ? trackingNumber : null
        });
    }

    [AuditOperation("Update", "IntakeReport", "id")]
    [HttpPost("{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, IntakeReviewRequest request, CancellationToken ct)
    {
        await using var transaction = await intake.Database.BeginTransactionAsync(ct);
        var report = await intake.ResidentIncidentReports.Include(r => r.Review)
            .SingleOrDefaultAsync(r => r.Id == id, ct);
        if (report == null)
        {
            return NotFound();
        }

        if (report.Review != null)
        {
            if (report.Review.Decision != request.Decision || report.Review.CategoryId != request.CategoryId)
            {
                return Conflict("The submission already has a final review.");
            }
            return Ok(report.Review);
        }

        if (request.Decision == ResidentIntakeReview.Approved)
        {
            if (request.CategoryId is null ||
                !await blotters.Categories.AnyAsync(category => category.CategoryId == request.CategoryId, ct))
            {
                return BadRequest("An existing incident category is required to approve a submission.");
            }
        }
        else if (request.CategoryId is not null)
        {
            return BadRequest("A rejected submission cannot have a filing category.");
        }

        report.Review = new ResidentIntakeReview
        {
            ReportId = report.Id,
            Decision = request.Decision,
            CategoryId = request.CategoryId,
            ReviewerOfficerId = OfficerId,
            ReviewedAtUtc = DateTimeOffset.UtcNow
        };
        await intake.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(report.Review);
    }

    [AuditOperation("Create", "BlotterRecord", ResultId = "RecordId")]
    [HttpPost("{id:guid}/convert")]
    public async Task<IActionResult> ConvertToBlotter(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BlotterCoordinatesDTO? coordinates,
        CancellationToken ct)
    {
        var report = await intake.ResidentIncidentReports.AsNoTracking().Include(r => r.Review)
            .SingleOrDefaultAsync(r => r.Id == id, ct);
        if (report == null)
        {
            return NotFound();
        }

        if (report.Review is not { Decision: ResidentIntakeReview.Approved, CategoryId: int categoryId })
        {
            return Conflict("An approved review is required before conversion.");
        }

        var trackingNumber = TrackingNumber(id);
        var existing = await blotters.BlotterRecords.AsNoTracking().Include(r => r.Details)
            .SingleOrDefaultAsync(r => r.TrackingNumber == trackingNumber, ct);
        if (existing != null)
        {
            return ExistingConversion(existing, coordinates);
        }

        if (!await blotters.Categories.AnyAsync(category => category.CategoryId == categoryId, ct))
        {
            return Conflict("The approved filing category is no longer available.");
        }

        // Use the existing unique tracking number as the durable cross-store link.
        var record = new BlotterRecord
        {
            TrackingNumber = trackingNumber,
            CategoryId = categoryId,
            DeskOfficerId = OfficerId,
            IncidentDate = DateTime.SpecifyKind(report.IncidentDateUtc, DateTimeKind.Utc),
            ReportedDate = DateTime.UtcNow,
            Location = report.Location,
            Narrative = report.Narrative,
            Status = "Pending"
        };
        try
        {
            await storage.InsertAsync(record, coordinates, ct);
        }
        catch (DbUpdateException)
        {
            existing = await blotters.BlotterRecords.AsNoTracking().Include(r => r.Details)
                .SingleOrDefaultAsync(r => r.TrackingNumber == trackingNumber, ct);
            if (existing == null)
            {
                throw;
            }
            return ExistingConversion(existing, coordinates);
        }

        return CreatedAtAction(nameof(BlotterRecordsController.GetBlotterRecord), "BlotterRecords",
            new { id = record.RecordId }, Receipt(record));
    }

    private IActionResult ExistingConversion(BlotterRecord record, BlotterCoordinatesDTO? coordinates)
    {
        if (coordinates != null &&
            (record.Details?.Latitude != coordinates.Latitude || record.Details?.Longitude != coordinates.Longitude))
        {
            return Conflict("The report has already been converted with different coordinates.");
        }

        return Ok(Receipt(record));
    }

    internal static string TrackingNumber(Guid id) => $"RI-{id:N}";
    private static object Receipt(BlotterRecord record) => new { record.RecordId, record.TrackingNumber };
}

public sealed record IntakeReviewRequest(
    [Required, RegularExpression("^(Approved|Rejected)$")] string Decision,
    [Range(1, int.MaxValue)] int? CategoryId);
