using BlotterSync.Audit;
using System.Data;
using System.Globalization;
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
            [FromQuery] bool? verified = null,
            CancellationToken ct = default)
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
                .OrderByDescending(b => b.IncidentDate).ThenByDescending(b => b.RecordId).ToListAsync(ct);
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
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> ExportBlotterRecordsToCSV(
            [FromQuery] bool includeArchived = false,
            [FromQuery] int? categoryId = null,
            [FromQuery] DateOnly? fromDate = null,
            [FromQuery] DateOnly? throughDate = null,
            [FromQuery] string? status = null,
            [FromQuery] string? location = null,
            [FromQuery] string? trackingNumber = null,
            CancellationToken ct = default)
        {
            if (fromDate > throughDate || fromDate == DateOnly.MinValue || throughDate == DateOnly.MaxValue)
                return BadRequest("Choose a valid incident date range in Philippine time.");

            var manila = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
            var query = AccessibleRecords();
            if (!includeArchived && status != BlotterRecord.ArchivedStatus)
                query = query.Where(b => b.Status != BlotterRecord.ArchivedStatus);
            if (categoryId is { } classification)
                query = query.Where(b => b.CategoryId == classification);
            if (fromDate is { } start)
            {
                var startUtc = TimeZoneInfo.ConvertTimeToUtc(start.ToDateTime(TimeOnly.MinValue), manila);
                query = query.Where(b => b.IncidentDate >= startUtc);
            }
            if (throughDate is { } end)
            {
                var endUtc = TimeZoneInfo.ConvertTimeToUtc(end.AddDays(1).ToDateTime(TimeOnly.MinValue), manila);
                query = query.Where(b => b.IncidentDate < endUtc);
            }
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(b => b.Status == status);
            if (!string.IsNullOrWhiteSpace(location))
            {
                var term = location.Trim().ToLowerInvariant();
                query = query.Where(b => b.Location.ToLower().Contains(term));
            }
            if (!string.IsNullOrWhiteSpace(trackingNumber))
            {
                var reference = trackingNumber.Trim().ToUpperInvariant();
                query = query.Where(b => b.TrackingNumber.ToUpper() == reference);
            }

            var records = query.AsNoTracking().OrderByDescending(b => b.IncidentDate).ThenByDescending(b => b.RecordId)
                .Select(b => new { b.TrackingNumber, Classification = b.Category.Name, b.IncidentDate, b.Location, b.Status, b.Narrative });

            Response.ContentType = "text/csv";
            var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, manila);
            Response.Headers.ContentDisposition = $"attachment; filename=Malanday_BlotterReport_{today:yyyyMMdd}.csv";
            await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                bufferSize: 16_384, leaveOpen: true) { NewLine = "\r\n" };
            await writer.WriteLineAsync("Tracking Number,Classification,Incident Date (PHT),Location,Status,Narrative".AsMemory(), ct);
            await foreach (var record in records.AsAsyncEnumerable().WithCancellation(ct))
            {
                var date = TimeZoneInfo.ConvertTimeFromUtc(record.IncidentDate, manila);
                var line = string.Join(",",
                    CsvField(record.TrackingNumber),
                    CsvField(record.Classification),
                    CsvField(date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                    CsvField(record.Location),
                    CsvField(record.Status),
                    CsvField(record.Narrative));
                await writer.WriteLineAsync(line.AsMemory(), ct);
            }
            await writer.FlushAsync(ct);
            return new EmptyResult();
        }

        [AuditOperation("Create", "BlotterRecord", ResultId = "RecordId")]
        [HttpPost]
        public async Task<ActionResult<BlotterRecordDTO>> CreateBlotterRecord([FromBody] CreateBlotterRecordDTO createDto, CancellationToken ct)
        {
            var referenceError = await _storage.ValidateReferencesAsync(createDto, ct);
            if (referenceError != null)
            {
                return BadRequest(referenceError);
            }

            var blotterRecord = _mapper.Map<BlotterRecord>(createDto);

            await _storage.InsertPendingAsync(blotterRecord, GetCurrentOfficerId(), createDto.Coordinates, ct);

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
