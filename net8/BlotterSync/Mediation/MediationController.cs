using BlotterSync.Audit;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Mediation;

[ApiController]
[Route("api/BlotterRecords/{recordId:int}/mediation")]
[Authorize(Roles = "Admin")]
public sealed class MediationController(BlotterSyncContext db) : ControllerBase
{
    [AuditOperation("Read", "MediationCase", "recordId")]
    [HttpGet]
    public async Task<IActionResult> History(int recordId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await db.BlotterRecords.AnyAsync(record => record.RecordId == recordId, ct))
        {
            return NotFound();
        }

        var hearings = await db.Set<MediationHearing>().AsNoTracking()
            .Where(hearing => hearing.RecordId == recordId)
            .OrderBy(hearing => hearing.StartsAtUtc).ThenBy(hearing => hearing.Id)
            .Select(hearing => new
            {
                hearing.Id,
                StartsAtUtc = AsUtc(hearing.StartsAtUtc),
                hearing.Venue,
                hearing.Outcome
            }).ToListAsync(ct);
        var summons = await db.Set<MediationSummons>().AsNoTracking()
            .Where(summons => summons.Hearing.RecordId == recordId)
            .OrderBy(summons => summons.IssuedAtUtc).ThenBy(summons => summons.Id)
            .Select(summons => new
            {
                summons.Id,
                summons.HearingId,
                summons.Party,
                summons.ResidentId,
                HearingStartsAtUtc = AsUtc(summons.HearingStartsAtUtc),
                summons.Venue,
                IssuedAtUtc = AsUtc(summons.IssuedAtUtc)
            }).ToListAsync(ct);
        var changes = await db.Set<MediationHearingChange>().AsNoTracking()
            .Where(change => change.Hearing.RecordId == recordId)
            .OrderBy(change => change.ChangedAtUtc).ThenBy(change => change.Id)
            .Select(change => new
            {
                change.Id,
                change.HearingId,
                change.OfficerId,
                change.Action,
                ChangedAtUtc = AsUtc(change.ChangedAtUtc),
                StartsAtUtc = AsUtc(change.StartsAtUtc),
                change.Venue,
                change.Outcome,
                change.SummonsId
            }).ToListAsync(ct);

        await transaction.CommitAsync(ct);
        return Ok(new { recordId, hearings, summons, changes });
    }

    [AuditOperation("Create", "MediationHearing", ResultId = "hearingId")]
    [HttpPost("hearings")]
    public async Task<IActionResult> Schedule(int recordId, HearingSchedule request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var record = await FindCaseAsync(recordId, ct);
        if (record == null) return NotFound();
        if (IsArchived(record)) return ArchivedCase();

        var hearing = new MediationHearing
        {
            RecordId = recordId,
            StartsAtUtc = request.StartsAt!.Value.UtcDateTime,
            Venue = request.Venue.Trim()
        };
        db.Add(hearing);
        RecordChange(hearing, "Scheduled");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return CreatedAtAction(nameof(History), new { recordId }, new { hearingId = hearing.Id });
    }

    [AuditOperation("Update", "MediationHearing", "hearingId")]
    [HttpPut("hearings/{hearingId:guid}/schedule")]
    public async Task<IActionResult> Reschedule(int recordId, Guid hearingId, HearingSchedule request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var record = await FindCaseAsync(recordId, ct);
        var hearing = await FindHearingAsync(recordId, hearingId, ct);
        if (record == null || hearing == null) return NotFound();
        if (IsArchived(record)) return ArchivedCase();
        if (hearing.Outcome != null) return Conflict("A hearing with a recorded outcome cannot be rescheduled.");

        var startsAtUtc = request.StartsAt!.Value.UtcDateTime;
        var venue = request.Venue.Trim();
        if (hearing.StartsAtUtc == startsAtUtc && hearing.Venue == venue) return NoContent();

        hearing.StartsAtUtc = startsAtUtc;
        hearing.Venue = venue;
        RecordChange(hearing, "Rescheduled");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    [AuditOperation("Create", "MediationSummons", ResultId = "summonsId")]
    [HttpPost("hearings/{hearingId:guid}/summons")]
    public async Task<IActionResult> RecordSummons(int recordId, Guid hearingId, HearingSummons request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var record = await FindCaseAsync(recordId, ct);
        var hearing = await FindHearingAsync(recordId, hearingId, ct);
        if (record == null || hearing == null) return NotFound();
        if (IsArchived(record)) return ArchivedCase();
        if (hearing.Outcome != null) return Conflict("A hearing with a recorded outcome cannot receive a summons.");

        var residentId = request.Party == "Complainant" ? record.ComplainantId : record.RespondentId;
        if (residentId == null)
        {
            return Conflict("The requested party is not linked to the formal case.");
        }

        var existing = await db.Set<MediationSummons>().AsNoTracking().SingleOrDefaultAsync(summons =>
            summons.HearingId == hearingId && summons.Party == request.Party && summons.ResidentId == residentId &&
            summons.HearingStartsAtUtc == hearing.StartsAtUtc && summons.Venue == hearing.Venue, ct);
        if (existing != null)
        {
            return Ok(new { summonsId = existing.Id });
        }

        var summons = new MediationSummons
        {
            HearingId = hearingId,
            ResidentId = residentId.Value,
            Party = request.Party,
            HearingStartsAtUtc = hearing.StartsAtUtc,
            Venue = hearing.Venue,
            IssuedAtUtc = DateTime.UtcNow
        };
        db.Add(summons);
        RecordChange(hearing, "SummonsRecorded", summons.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return CreatedAtAction(nameof(History), new { recordId }, new { summonsId = summons.Id });
    }

    [AuditOperation("Update", "MediationHearing", "hearingId")]
    [HttpPut("hearings/{hearingId:guid}/outcome")]
    public async Task<IActionResult> RecordOutcome(int recordId, Guid hearingId, HearingOutcome request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var record = await FindCaseAsync(recordId, ct);
        var hearing = await FindHearingAsync(recordId, hearingId, ct);
        if (record == null || hearing == null) return NotFound();
        if (IsArchived(record)) return ArchivedCase();

        var outcome = request.Outcome.Trim();
        if (hearing.Outcome != null)
        {
            return hearing.Outcome == outcome ? NoContent() : Conflict("The hearing already has a recorded outcome.");
        }

        hearing.Outcome = outcome;
        RecordChange(hearing, "OutcomeRecorded");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    private Task<BlotterRecord?> FindCaseAsync(int recordId, CancellationToken ct) =>
        db.BlotterRecords.AsNoTracking().SingleOrDefaultAsync(record => record.RecordId == recordId, ct);

    private Task<MediationHearing?> FindHearingAsync(int recordId, Guid hearingId, CancellationToken ct) =>
        db.Set<MediationHearing>().SingleOrDefaultAsync(hearing => hearing.Id == hearingId && hearing.RecordId == recordId, ct);

    private void RecordChange(MediationHearing hearing, string action, Guid? summonsId = null) =>
        db.Add(new MediationHearingChange
        {
            HearingId = hearing.Id,
            OfficerId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            Action = action,
            ChangedAtUtc = DateTime.UtcNow,
            StartsAtUtc = hearing.StartsAtUtc,
            Venue = hearing.Venue,
            Outcome = hearing.Outcome,
            SummonsId = summonsId
        });

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static bool IsArchived(BlotterRecord record) => record.Status == BlotterRecord.ArchivedStatus;
    private ConflictObjectResult ArchivedCase() => Conflict("Archived cases have read-only mediation history.");
}

public sealed record HearingSchedule([Required] DateTimeOffset? StartsAt, [Required, StringLength(255)] string Venue);

public sealed record HearingSummons([Required, RegularExpression("^(Complainant|Respondent)$")] string Party);
public sealed record HearingOutcome([Required, StringLength(4000)] string Outcome);
