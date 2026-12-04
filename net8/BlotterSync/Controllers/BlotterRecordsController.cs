using BlotterSync.Audit;
using System.Data;
using System.Security.Claims;
using System.Text;
using AutoMapper;
using BlotterSync.DTOs;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static BlotterSync.DTOs.BlotterRecordDTOs;

namespace BlotterSync.Controllers
{
    [Authorize(Policy = "BlotterStaff")]
    [Route("api/[controller]")]
    [ApiController]
    public class BlotterRecordsController : ControllerBase
    {
        private readonly BlotterSyncContext _context;
        private readonly IMapper _mapper;
        private readonly BlotterRecordStorage _storage;

        public BlotterRecordsController(BlotterSyncContext context, IMapper mapper, BlotterRecordStorage storage)
        {
            _context = context;
            _mapper = mapper;
            _storage = storage;
        }

        [AuditOperation("Read", "BlotterRecord")]
        [HttpGet]
        public async Task<ActionResult<IEnumerable<BlotterRecordDTO>>> GetBlotterRecords(
            [FromQuery] string? searchStatus,
            [FromQuery] string? searchLocation,
            [FromQuery] bool includeArchived = false,
            [FromQuery] string? trackingNumber = null,
            [FromQuery] int? categoryId = null,
            [FromQuery] DateTimeOffset? incidentFrom = null,
            [FromQuery] DateTimeOffset? incidentBefore = null,
            [FromQuery] bool? verified = null)
        {
            var query = AccessibleRecords();
            if (!includeArchived)
            {
                query = query.Where(b => b.Status != BlotterRecord.ArchivedStatus);
            }

            if (!string.IsNullOrWhiteSpace(searchStatus))
            {
                query = query.Where(b => b.Status.Contains(searchStatus));
            }

            if (!string.IsNullOrWhiteSpace(searchLocation))
            {
                query = query.Where(b => b.Location.Contains(searchLocation));
            }

            if (incidentFrom.HasValue && incidentBefore.HasValue && incidentFrom >= incidentBefore)
            {
                return BadRequest("The incident start must precede the exclusive end.");
            }

            if (!string.IsNullOrWhiteSpace(trackingNumber))
            {
                query = query.Where(b => b.TrackingNumber == trackingNumber.Trim());
            }

            if (categoryId.HasValue)
            {
                query = query.Where(b => b.CategoryId == categoryId.Value);
            }

            if (incidentFrom is { } from)
            {
                query = query.Where(b => b.IncidentDate >= from.UtcDateTime);
            }

            if (incidentBefore is { } before)
            {
                query = query.Where(b => b.IncidentDate < before.UtcDateTime);
            }

            if (verified.HasValue)
            {
                query = query.Where(b => (b.Details != null && b.Details.VerifiedAtUtc != null) == verified.Value);
            }

            var records = await query.AsNoTracking().Include(b => b.Details)
                .OrderByDescending(b => b.IncidentDate).ThenByDescending(b => b.RecordId).ToListAsync();
            return Ok(_mapper.Map<IEnumerable<BlotterRecordDTO>>(records));
        }

        [AllowAnonymous]
        [HttpGet("Public")]
        public IActionResult GetPublicBlotterData()
            => Problem(statusCode: StatusCodes.Status410Gone, title: "Public incident data is unavailable.");

        [AuditOperation("Read", "BlotterRecord", "id")]
        [HttpGet("{id:int}")]
        public async Task<ActionResult<BlotterRecordDTO>> GetBlotterRecord(int id)
        {
            var record = await AccessibleRecords().AsNoTracking().Include(b => b.Details).FirstOrDefaultAsync(b => b.RecordId == id);

            if (record == null)
            {
                return NotFound();
            }

            var response = _mapper.Map<BlotterRecordDTO>(record);
            if (record.Details is { Latitude: double latitude, Longitude: double longitude })
            {
                response.Coordinates = new BlotterCoordinatesDTO(latitude, longitude);
            }
            return Ok(response);
        }

        [Authorize(Roles = "Admin")]
        [AuditOperation("Export", "BlotterRecord")]
        [HttpGet("Export")]
        public async Task<IActionResult> ExportBlotterRecordsToCSV([FromQuery] bool includeArchived = false)
        {
            var query = AccessibleRecords();
            if (!includeArchived)
            {
                query = query.Where(b => b.Status != BlotterRecord.ArchivedStatus);
            }

            var records = await query.OrderByDescending(b => b.IncidentDate).ToListAsync();

            var builder = new StringBuilder();
            builder.AppendLine("Tracking Number,Incident Date,Location,Status,Narrative");

            foreach (var record in records)
            {
                builder.AppendLine(string.Join(",",
                    CsvField(record.TrackingNumber),
                    CsvField(record.IncidentDate.ToString("yyyy-MM-dd HH:mm")),
                    CsvField(record.Location),
                    CsvField(record.Status),
                    CsvField(record.Narrative)));
            }

            var csvBytes = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(builder.ToString()))
                .ToArray();

            return File(csvBytes, "text/csv", $"Malanday_BlotterReport_{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [AuditOperation("Create", "BlotterRecord", ResultId = "RecordId")]
        [HttpPost]
        public async Task<ActionResult<BlotterRecordDTO>> CreateBlotterRecord([FromBody] CreateBlotterRecordDTO createDto, CancellationToken ct)
        {
            var referenceError = await ValidateReferencesAsync(createDto);
            if (referenceError != null)
            {
                return BadRequest(referenceError);
            }

            var blotterRecord = _mapper.Map<BlotterRecord>(createDto);

            blotterRecord.DeskOfficerId = GetCurrentOfficerId();
            blotterRecord.TrackingNumber = $"BS-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString()[..5].ToUpper()}";
            blotterRecord.ReportedDate = DateTime.UtcNow;
            blotterRecord.Status = "Pending";

            await _storage.InsertAsync(blotterRecord, createDto.Coordinates, ct);

            var returnDto = _mapper.Map<BlotterRecordDTO>(blotterRecord);

            return CreatedAtAction(nameof(GetBlotterRecord), new { id = blotterRecord.RecordId }, returnDto);
        }

        [AuditOperation("Update", "BlotterRecord", "id")]
        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateBlotterRecord(int id, [FromBody] UpdateBlotterRecordDTO updateDto, CancellationToken ct)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var existingRecord = await AccessibleRecords().Include(b => b.Details).FirstOrDefaultAsync(b => b.RecordId == id, ct);
            if (existingRecord == null)
            {
                return NotFound();
            }

            if (existingRecord.Status == BlotterRecord.ArchivedStatus)
            {
                return Conflict("Archived blotter records cannot be updated.");
            }

            if (existingRecord.Narrative != updateDto.Narrative && existingRecord.Details is { } details)
            {
                details.VerifiedAtUtc = null;
                details.VerifiedByOfficerId = null;
            }

            _mapper.Map(updateDto, existingRecord);

            if (existingRecord.Status == "Resolved" && existingRecord.ResolutionDate == null)
            {
                existingRecord.ResolutionDate = DateTime.UtcNow;
            }

            return await SaveRecordChangeAsync(transaction, ct);
        }

        [AuditOperation("Verify", "BlotterRecord", "id")]
        [HttpPost("{id:int}/Verify")]
        public async Task<IActionResult> VerifyBlotterRecord(int id, CancellationToken ct)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var record = await AccessibleRecords().Include(b => b.Details).FirstOrDefaultAsync(b => b.RecordId == id, ct);
            if (record == null)
            {
                return NotFound();
            }

            if (record.Status == BlotterRecord.ArchivedStatus)
            {
                return Conflict("Archived blotter records cannot be verified.");
            }

            var details = record.Details ??= new BlotterRecordDetails();
            if (details.VerifiedAtUtc != null)
            {
                return NoContent();
            }

            details.VerifiedAtUtc = DateTime.UtcNow;
            details.VerifiedByOfficerId = GetCurrentOfficerId();
            return await SaveRecordChangeAsync(transaction, ct);
        }

        [AuditOperation("Archive", "BlotterRecord", "id")]
        [HttpPost("{id:int}/Archive")]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> ArchiveBlotterRecord(int id, CancellationToken ct)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var record = await AccessibleRecords().Include(b => b.Details).FirstOrDefaultAsync(b => b.RecordId == id, ct);
            if (record == null)
            {
                return NotFound();
            }

            if (record.Status == BlotterRecord.ArchivedStatus)
            {
                return NoContent();
            }

            var details = record.Details ??= new BlotterRecordDetails();
            details.ArchivedAtUtc = DateTime.UtcNow;
            details.StatusBeforeArchive = record.Status;
            record.Status = BlotterRecord.ArchivedStatus;
            return await SaveRecordChangeAsync(transaction, ct);
        }

        private async Task<IActionResult> SaveRecordChangeAsync(IDbContextTransaction transaction, CancellationToken ct)
        {
            try
            {
                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return NoContent();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict("The blotter record changed. Reload it and try again.");
            }
        }

        private IQueryable<BlotterRecord> AccessibleRecords()
        {
            if (User.IsInRole("Admin"))
            {
                return _context.BlotterRecords;
            }

            var officerId = GetCurrentOfficerId();
            return _context.BlotterRecords.Where(b => b.DeskOfficerId == officerId);
        }

        private int GetCurrentOfficerId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        private async Task<string?> ValidateReferencesAsync(CreateBlotterRecordDTO dto)
        {
            if (!await _context.Categories.AnyAsync(c => c.CategoryId == dto.CategoryId))
            {
                return "Unknown incident category.";
            }

            if (dto.ComplainantId != null && !await _context.Residents.AnyAsync(r => r.ResidentId == dto.ComplainantId))
            {
                return "Complainant not found.";
            }

            if (dto.RespondentId != null && !await _context.Residents.AnyAsync(r => r.ResidentId == dto.RespondentId))
            {
                return "Respondent not found.";
            }

            return null;
        }

        private static string CsvField(string? value)
        {
            value ??= string.Empty;

            if (value.Length > 0 && "=+-@\t\r".Contains(value[0]))
            {
                value = "'" + value;
            }

            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
    }
}