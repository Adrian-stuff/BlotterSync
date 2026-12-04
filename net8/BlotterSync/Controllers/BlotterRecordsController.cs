using System.Security.Claims;
using System.Text;
using AutoMapper;
using BlotterSync.DTOs;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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

        public BlotterRecordsController(BlotterSyncContext context, IMapper mapper)
        {
            _context = context;
            _mapper = mapper;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<BlotterRecordDTO>>> GetBlotterRecords(
            [FromQuery] string? searchStatus,
            [FromQuery] string? searchLocation,
            [FromQuery] bool includeArchived = false)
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

            var records = await query.OrderByDescending(b => b.IncidentDate).ToListAsync();
            return Ok(_mapper.Map<IEnumerable<BlotterRecordDTO>>(records));
        }

        [AllowAnonymous]
        [HttpGet("Public")]
        public IActionResult GetPublicBlotterData()
            => Problem(statusCode: StatusCodes.Status410Gone, title: "Public incident data is unavailable.");

        [HttpGet("{id:int}")]
        public async Task<ActionResult<BlotterRecordDTO>> GetBlotterRecord(int id)
        {
            var record = await AccessibleRecords().FirstOrDefaultAsync(b => b.RecordId == id);

            if (record == null)
            {
                return NotFound();
            }

            return Ok(_mapper.Map<BlotterRecordDTO>(record));
        }

        [Authorize(Roles = "Admin")]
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

        [HttpPost]
        public async Task<ActionResult<BlotterRecordDTO>> CreateBlotterRecord([FromBody] CreateBlotterRecordDTO createDto)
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

            _context.BlotterRecords.Add(blotterRecord);
            await _context.SaveChangesAsync();

            var returnDto = _mapper.Map<BlotterRecordDTO>(blotterRecord);

            return CreatedAtAction(nameof(GetBlotterRecord), new { id = blotterRecord.RecordId }, returnDto);
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateBlotterRecord(int id, [FromBody] UpdateBlotterRecordDTO updateDto)
        {
            var existingRecord = await AccessibleRecords().FirstOrDefaultAsync(b => b.RecordId == id);
            if (existingRecord == null)
            {
                return NotFound();
            }

            if (existingRecord.Status == BlotterRecord.ArchivedStatus)
            {
                return Conflict("Archived blotter records cannot be updated.");
            }

            _mapper.Map(updateDto, existingRecord);

            if (existingRecord.Status == "Resolved" && existingRecord.ResolutionDate == null)
            {
                existingRecord.ResolutionDate = DateTime.UtcNow;
            }

            return await SaveRecordChangeAsync();
        }

        [HttpPost("{id:int}/Archive")]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> ArchiveBlotterRecord(int id)
        {
            var record = await AccessibleRecords().FirstOrDefaultAsync(b => b.RecordId == id);
            if (record == null)
            {
                return NotFound();
            }

            if (record.Status == BlotterRecord.ArchivedStatus)
            {
                return NoContent();
            }

            record.Status = BlotterRecord.ArchivedStatus;
            return await SaveRecordChangeAsync();
        }

        private async Task<IActionResult> SaveRecordChangeAsync()
        {
            try
            {
                await _context.SaveChangesAsync();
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