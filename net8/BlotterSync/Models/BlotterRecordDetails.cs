using Microsoft.EntityFrameworkCore;
using static BlotterSync.DTOs.BlotterRecordDTOs;

namespace BlotterSync.Models;

public sealed class BlotterRecordDetails
{
    public int RecordId { get; set; }
    public BlotterRecord Record { get; set; } = null!;
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime? VerifiedAtUtc { get; set; }
    public int? VerifiedByOfficerId { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }
    public string? StatusBeforeArchive { get; set; }
}

public sealed class BlotterRecordStorage(BlotterSyncContext db)
{
    public async Task InitializeAsync()
    {
        // Existing operational databases were created with EnsureCreated.
        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "BlotterRecordDetails" (
                    "RecordId" INTEGER NOT NULL PRIMARY KEY REFERENCES "BlotterRecords" ("RecordId") ON DELETE CASCADE,
                    "Latitude" REAL NULL,
                    "Longitude" REAL NULL,
                    "VerifiedAtUtc" TEXT NULL,
                    "VerifiedByOfficerId" INTEGER NULL,
                    "ArchivedAtUtc" TEXT NULL,
                    "StatusBeforeArchive" TEXT NULL,
                    CONSTRAINT "CK_BlotterRecordDetails_Coordinates" CHECK (
                        ("Latitude" IS NULL AND "Longitude" IS NULL)
                        OR ("Latitude" IS NOT NULL AND "Longitude" IS NOT NULL
                            AND "Latitude" BETWEEN -90 AND 90 AND "Longitude" BETWEEN -180 AND 180))
                );
                """);
        }
        else if (db.Database.IsSqlServer())
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF OBJECT_ID(N'dbo.BlotterRecordDetails', N'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.BlotterRecordDetails (
                        RecordId int NOT NULL PRIMARY KEY REFERENCES dbo.BlotterRecords (RecordId) ON DELETE CASCADE,
                        Latitude float NULL,
                        Longitude float NULL,
                        VerifiedAtUtc datetime2 NULL,
                        VerifiedByOfficerId int NULL,
                        ArchivedAtUtc datetime2 NULL,
                        StatusBeforeArchive nvarchar(50) NULL,
                        CONSTRAINT CK_BlotterRecordDetails_Coordinates CHECK (
                            (Latitude IS NULL AND Longitude IS NULL)
                            OR (Latitude IS NOT NULL AND Longitude IS NOT NULL
                                AND Latitude BETWEEN -90 AND 90 AND Longitude BETWEEN -180 AND 180))
                    );
                END;
                """);
        }
    }

    public async Task<string?> ValidateReferencesAsync(CreateBlotterRecordDTO dto, CancellationToken ct)
    {
        if (!await db.Categories.AnyAsync(c => c.CategoryId == dto.CategoryId, ct))
            return "Unknown incident category.";
        if (dto.ComplainantId is int complainant && !await db.Residents.AnyAsync(r => r.ResidentId == complainant, ct))
            return "Complainant not found.";
        if (dto.RespondentId is int respondent && !await db.Residents.AnyAsync(r => r.ResidentId == respondent, ct))
            return "Respondent not found.";
        return null;
    }

    public Task InsertPendingAsync(BlotterRecord record, int officerId, BlotterCoordinatesDTO? coordinates,
        CancellationToken ct, string? trackingNumber = null)
    {
        record.DeskOfficerId = officerId;
        record.TrackingNumber = trackingNumber ?? $"BS-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString()[..5].ToUpper()}";
        record.ReportedDate = DateTime.UtcNow;
        record.Status = "Pending";
        return InsertAsync(record, coordinates, ct);
    }

    public async Task InsertAsync(BlotterRecord record, BlotterCoordinatesDTO? coordinates, CancellationToken ct)
    {
        if (coordinates != null)
        {
            record.Details = new BlotterRecordDetails
            {
                Latitude = coordinates.Latitude,
                Longitude = coordinates.Longitude
            };
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        db.BlotterRecords.Add(record);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }
}
