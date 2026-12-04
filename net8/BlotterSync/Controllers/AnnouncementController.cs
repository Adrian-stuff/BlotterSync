using System.Data;
using System.Security.Claims;
using BlotterSync.Audit;
using BlotterSync.DTOs;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public sealed class AnnouncementsController(BlotterSyncContext db) : ControllerBase
{
    private int OfficerId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [AllowAnonymous]
    [HttpGet("Active")]
    public async Task<IActionResult> GetActiveAnnouncement(CancellationToken ct)
    {
        var announcement = await PublicAnnouncements().FirstOrDefaultAsync(ct);
        return announcement is null ? NotFound("No active announcements.") : Ok(announcement);
    }

    [AllowAnonymous]
    [HttpGet("Published")]
    public async Task<IActionResult> Published(CancellationToken ct) =>
        Ok(await PublicAnnouncements().Take(100).ToListAsync(ct));

    [AuditOperation("Read", "Announcement")]
    [HttpGet("Manage")]
    public async Task<IActionResult> Manage(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        // Keep drafts and reviewed advisories accessible even when published history grows.
        return Ok(await db.Announcements.AsNoTracking()
            .OrderByDescending(a => a.Stage == Announcement.Draft || a.Stage == Announcement.Reviewed)
            .ThenByDescending(a => a.Id)
            .Select(a => new
            {
                announcementId = a.Id,
                a.Message,
                severity = a.Severity ?? "Info",
                stage = a.Stage ?? Announcement.Published,
                expiresAtUtc = AsUtc(a.ExpiresAtUtc),
                isActive = a.IsActive && (a.ExpiresAtUtc == null || a.ExpiresAtUtc > now)
            }).Take(100).ToListAsync(ct));
    }

    [AuditOperation("Create", "Announcement", ResultId = "announcementId")]
    [HttpPost]
    public async Task<IActionResult> CreateDraft(AnnouncementDraftDTO request, CancellationToken ct)
    {
        if (request.ExpiresAtUtc!.Value.UtcDateTime <= DateTime.UtcNow)
        {
            return BadRequest("Expiration must be in the future.");
        }

        var announcement = new Announcement
        {
            Message = request.Message.Trim(),
            Severity = request.Severity,
            ExpiresAtUtc = request.ExpiresAtUtc.Value.UtcDateTime,
            DatePosted = DateTime.UtcNow,
            PostedByOfficerId = OfficerId,
            Stage = Announcement.Draft,
            IsActive = false
        };
        db.Announcements.Add(announcement);
        await db.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, new { announcementId = announcement.Id, stage = announcement.Stage });
    }

    [AuditOperation("Update", "Announcement", "id")]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateDraft(int id, AnnouncementDraftDTO request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var announcement = await db.Announcements.SingleOrDefaultAsync(a => a.Id == id, ct);
        if (announcement == null) return NotFound();
        if (announcement.Stage != Announcement.Draft) return Conflict("Only drafts can be edited.");
        if (request.ExpiresAtUtc!.Value.UtcDateTime <= DateTime.UtcNow) return BadRequest("Expiration must be in the future.");

        announcement.Message = request.Message.Trim();
        announcement.Severity = request.Severity;
        announcement.ExpiresAtUtc = request.ExpiresAtUtc.Value.UtcDateTime;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    [AuditOperation("Review", "Announcement", "id")]
    [HttpPost("{id:int}/Review")]
    public Task<IActionResult> Review(int id, CancellationToken ct) =>
        AdvanceAsync(id, Announcement.Draft, Announcement.Reviewed, ct);

    [AuditOperation("Publish", "Announcement", "id")]
    [HttpPost("{id:int}/Publish")]
    public Task<IActionResult> Publish(int id, CancellationToken ct) =>
        AdvanceAsync(id, Announcement.Reviewed, Announcement.Published, ct);

    private async Task<IActionResult> AdvanceAsync(int id, string requiredStage, string nextStage, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var announcement = await db.Announcements.SingleOrDefaultAsync(a => a.Id == id, ct);
        if (announcement == null) return NotFound();
        if (announcement.Stage == nextStage) return NoContent();
        if (announcement.Stage != requiredStage) return Conflict($"The advisory must be {requiredStage} first.");

        var now = DateTime.UtcNow;
        if (announcement.ExpiresAtUtc == null || announcement.ExpiresAtUtc <= now)
        {
            return Conflict("An advisory needs a future expiration to advance.");
        }

        announcement.Stage = nextStage;
        if (nextStage == Announcement.Published)
        {
            announcement.IsActive = true;
            announcement.DatePosted = now;
            announcement.PostedByOfficerId = OfficerId;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    private IQueryable<PublicAnnouncementDTO> PublicAnnouncements()
    {
        var now = DateTime.UtcNow;
        return db.Announcements.AsNoTracking()
            .Where(a => a.IsActive && (a.Stage == Announcement.Published || a.Stage == null) &&
                (a.ExpiresAtUtc == null || a.ExpiresAtUtc > now))
            .OrderByDescending(a => a.DatePosted).ThenByDescending(a => a.Id)
            .Select(a => new PublicAnnouncementDTO(a.Message, DateTime.SpecifyKind(a.DatePosted, DateTimeKind.Utc),
                a.Severity ?? "Info", AsUtc(a.ExpiresAtUtc)));
    }

    private static DateTime? AsUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
