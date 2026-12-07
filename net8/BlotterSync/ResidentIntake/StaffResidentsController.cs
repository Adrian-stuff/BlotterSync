using BlotterSync.Audit;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.ResidentIntake;

// Residents must be verified before they can submit incidents. Administrators check identity
// at the barangay desk, then approve the account here.
[ApiController]
[Route("api/staff/residents")]
[Authorize(Roles = "Admin")]
public sealed class StaffResidentsController(ResidentIntakeDbContext intake) : ControllerBase
{
    [AuditOperation("Read", "ResidentProfile")]
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct, bool includeVerified = false,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 100)] int limit = 25)
    {
        var query = intake.ResidentProfiles.AsNoTracking();
        if (!includeVerified)
        {
            query = query.Where(profile => profile.VerifiedAtUtc == null);
        }

        var profiles = await query.OrderBy(profile => profile.VerifiedAtUtc != null)
            .ThenBy(profile => profile.LastName).ThenBy(profile => profile.FirstName).ThenBy(profile => profile.Id)
            .Skip(offset).Take(limit)
            .Select(profile => new
            {
                residentId = profile.Id,
                profile.FirstName,
                profile.LastName,
                profile.Address,
                profile.ContactNumber,
                VerifiedAtUtc = profile.VerifiedAtUtc == null ? (DateTime?)null : DateTime.SpecifyKind(profile.VerifiedAtUtc.Value, DateTimeKind.Utc),
                verificationStatus = profile.VerifiedAtUtc == null ? "Pending" : "Approved"
            })
            .ToListAsync(ct);
        return Ok(profiles);
    }

    // Repeating the approval keeps the original verification time.
    [AuditOperation("Update", "ResidentProfile", "id")]
    [HttpPost("{id:guid}/verify")]
    public async Task<IActionResult> Verify(Guid id, CancellationToken ct)
    {
        var profile = await intake.ResidentProfiles.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (profile == null)
        {
            return NotFound();
        }

        profile.VerifiedAtUtc ??= DateTime.UtcNow;
        await intake.SaveChangesAsync(ct);
        return Ok(new
        {
            residentId = profile.Id,
            verifiedAtUtc = DateTime.SpecifyKind(profile.VerifiedAtUtc.Value, DateTimeKind.Utc),
            verificationStatus = "Approved"
        });
    }
}
