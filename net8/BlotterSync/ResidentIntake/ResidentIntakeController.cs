using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using BlotterSync.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace BlotterSync.ResidentIntake;

[ApiController]
[Route("api/resident")]
[Authorize(Policy = "ResidentAccount")]
public sealed class ResidentIntakeController(
    ResidentIntakeDbContext db,
    IPasswordHasher<ResidentProfile> passwordHasher,
    SigningCredentials signingCredentials,
    IConfiguration configuration) : ControllerBase
{
    public const string AccountTypeClaim = "blottersync_account_type";
    public const string ResidentAccountType = "resident";

    private Guid ProfileId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [AllowAnonymous]
    [EnableRateLimiting("resident-onboarding")]
    [HttpPost("register")]
    public async Task<IActionResult> Register(ResidentRegistration request, CancellationToken ct)
    {
        var profile = new ResidentProfile
        {
            Username = NormalizeUsername(request.Username),
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Address = request.Address.Trim(),
            ContactNumber = request.ContactNumber?.Trim()
        };

        profile.PasswordHash = passwordHasher.HashPassword(profile, request.Password);
        db.ResidentProfiles.Add(profile);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            return Conflict("That username is already registered.");
        }

        return StatusCode(StatusCodes.Status201Created, new { verificationStatus = "Pending" });
    }

    [AllowAnonymous]
    [EnableRateLimiting("resident-onboarding")]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginDTO request, CancellationToken ct)
    {
        var username = NormalizeUsername(request.Username);
        var profile = await db.ResidentProfiles.SingleOrDefaultAsync(p => p.Username == username, ct);
        if (profile is null)
        {
            return Unauthorized("Invalid username or password.");
        }

        var result = passwordHasher.VerifyHashedPassword(profile, profile.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
        {
            return Unauthorized("Invalid username or password.");
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            profile.PasswordHash = passwordHasher.HashPassword(profile, request.Password);
            await db.SaveChangesAsync(ct);
        }

        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"],
            audience: configuration["Jwt:Audience"],
            claims: [
                new Claim(ClaimTypes.NameIdentifier, profile.Id.ToString()),
                new Claim(AccountTypeClaim, ResidentAccountType)
            ],
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: signingCredentials);
        return Ok(new { token = new JwtSecurityTokenHandler().WriteToken(token) });
    }

    [HttpGet("profile")]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        var profile = await db.ResidentProfiles.AsNoTracking()
            .Where(p => p.Id == ProfileId)
            .Select(p => new
            {
                p.FirstName,
                p.LastName,
                p.Address,
                p.ContactNumber,
                VerificationStatus = p.VerifiedAtUtc == null ? "Pending" : "Approved"
            })
            .SingleOrDefaultAsync(ct);
        return profile is null ? Unauthorized() : Ok(profile);
    }

    [HttpPost("incident-reports")]
    public async Task<IActionResult> SubmitIncident(ResidentIncidentSubmission request, CancellationToken ct)
    {
        // Read approval and insert under the same SQLite write transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var profileId = ProfileId;
        if (!await db.ResidentProfiles.AnyAsync(p => p.Id == profileId && p.VerifiedAtUtc != null, ct))
        {
            return Forbid();
        }

        var incidentDate = request.IncidentDate.UtcDateTime;
        var location = request.Location.Trim();
        var narrative = request.Narrative.Trim();
        var existing = await db.ResidentIncidentReports.AsNoTracking()
            .Where(report => report.ResidentProfileId == profileId && report.IncidentDateUtc == incidentDate &&
                report.Location == location && report.Narrative == narrative)
            .OrderBy(report => report.SubmittedAtUtc)
            .Select(report => new
            {
                reportId = report.Id,
                status = report.Review == null ? "Submitted" : report.Review.Decision
            })
            .FirstOrDefaultAsync(ct);
        if (existing != null)
        {
            return Ok(existing);
        }

        var report = new ResidentIncidentReport
        {
            ResidentProfileId = profileId,
            IncidentDateUtc = incidentDate,
            SubmittedAtUtc = DateTime.UtcNow,
            Location = location,
            Narrative = narrative
        };
        db.ResidentIncidentReports.Add(report);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return CreatedAtAction(nameof(GetIncident), new { id = report.Id }, new { reportId = report.Id, status = "Submitted" });
    }

    [HttpGet("incident-reports/{id:guid}")]
    public async Task<IActionResult> GetIncident(Guid id, CancellationToken ct)
    {
        var report = await db.ResidentIncidentReports.AsNoTracking()
            .Where(r => r.Id == id && r.ResidentProfileId == ProfileId)
            .Select(r => new
            {
                reportId = r.Id,
                IncidentDateUtc = DateTime.SpecifyKind(r.IncidentDateUtc, DateTimeKind.Utc),
                SubmittedAtUtc = DateTime.SpecifyKind(r.SubmittedAtUtc, DateTimeKind.Utc),
                r.Location,
                r.Narrative,
                status = r.Review == null ? "Submitted" : r.Review.Decision
            })
            .SingleOrDefaultAsync(ct);
        return report == null ? NotFound() : Ok(report);
    }

    private static string NormalizeUsername(string username) => username.Trim().ToUpperInvariant();
}

public sealed record ResidentRegistration(
    [Required, RegularExpression("^[A-Za-z0-9._-]{3,50}$")] string Username,
    [Required, StringLength(100, MinimumLength = 8)] string Password,
    [Required, StringLength(100)] string FirstName,
    [Required, StringLength(100)] string LastName,
    [Required, StringLength(255)] string Address,
    [StringLength(20)] string? ContactNumber);

public sealed record ResidentIncidentSubmission(
    DateTimeOffset IncidentDate,
    [Required, StringLength(255)] string Location,
    [Required, StringLength(12000)] string Narrative) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (IncidentDate == default)
        {
            yield return new ValidationResult("An incident date and time is required.", [nameof(IncidentDate)]);
        }
    }
}
