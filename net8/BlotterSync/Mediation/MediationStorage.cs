using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Mediation;

public sealed class MediationHearing
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int RecordId { get; set; }
    public DateTime StartsAtUtc { get; set; }
    public string Venue { get; set; } = null!;
    public string? Outcome { get; set; }
}

public sealed class MediationSummons
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HearingId { get; set; }
    public MediationHearing Hearing { get; set; } = null!;
    public int ResidentId { get; set; }
    public string Party { get; set; } = null!;
    public DateTime HearingStartsAtUtc { get; set; }
    public string Venue { get; set; } = null!;
    public DateTime IssuedAtUtc { get; set; }
}

public sealed class MediationHearingChange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HearingId { get; set; }
    public MediationHearing Hearing { get; set; } = null!;
    public int OfficerId { get; set; }
    public string Action { get; set; } = null!;
    public DateTime ChangedAtUtc { get; set; }
    public DateTime StartsAtUtc { get; set; }
    public string Venue { get; set; } = null!;
    public string? Outcome { get; set; }
    public Guid? SummonsId { get; set; }
}

internal sealed class MediationStorage(BlotterSyncContext db)
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<MediationHearing>(hearing =>
        {
            hearing.ToTable("MediationHearings");
            hearing.HasOne<BlotterRecord>().WithMany().HasForeignKey(row => row.RecordId).OnDelete(DeleteBehavior.Restrict);
            hearing.Property(row => row.Venue).HasMaxLength(255);
            hearing.Property(row => row.Outcome).HasMaxLength(4000);
        });
        model.Entity<MediationSummons>(summons =>
        {
            summons.ToTable("MediationSummons");
            summons.HasOne(row => row.Hearing).WithMany().HasForeignKey(row => row.HearingId).OnDelete(DeleteBehavior.Restrict);
            summons.HasOne<Resident>().WithMany().HasForeignKey(row => row.ResidentId).OnDelete(DeleteBehavior.Restrict);
            summons.Property(row => row.Party).HasMaxLength(20);
            summons.Property(row => row.Venue).HasMaxLength(255);
        });
        model.Entity<MediationHearingChange>(change =>
        {
            change.ToTable("MediationHearingChanges");
            change.HasOne(row => row.Hearing).WithMany().HasForeignKey(row => row.HearingId).OnDelete(DeleteBehavior.Restrict);
            change.HasOne<Officer>().WithMany().HasForeignKey(row => row.OfficerId).OnDelete(DeleteBehavior.Restrict);
            change.HasOne<MediationSummons>().WithMany().HasForeignKey(row => row.SummonsId).OnDelete(DeleteBehavior.Restrict);
            change.Property(row => row.Action).HasMaxLength(30);
            change.Property(row => row.Venue).HasMaxLength(255);
            change.Property(row => row.Outcome).HasMaxLength(4000);
        });
    }

    public async Task InitializeAsync()
    {
        // Existing operational stores use EnsureCreated, which skips adding tables to populated databases.
        var sqlServer = db.Database.IsSqlServer();
        var uuid = sqlServer ? "uniqueidentifier" : "TEXT";
        var timestamp = sqlServer ? "datetime2" : "TEXT";
        var venue = sqlServer ? "nvarchar(255)" : "TEXT";
        var note = sqlServer ? "nvarchar(4000)" : "TEXT";
        var party = sqlServer ? "nvarchar(20)" : "TEXT";
        var label = sqlServer ? "nvarchar(30)" : "TEXT";

        await using var transaction = await db.Database.BeginTransactionAsync();
        await CreateTableAsync("MediationHearings", $"""
            Id {uuid} NOT NULL PRIMARY KEY,
            RecordId int NOT NULL REFERENCES BlotterRecords (RecordId),
            StartsAtUtc {timestamp} NOT NULL,
            Venue {venue} NOT NULL,
            Outcome {note} NULL
            """, "RecordId");
        await CreateTableAsync("MediationSummons", $"""
            Id {uuid} NOT NULL PRIMARY KEY,
            HearingId {uuid} NOT NULL REFERENCES MediationHearings (Id),
            ResidentId int NOT NULL REFERENCES Residents (ResidentId),
            Party {party} NOT NULL,
            HearingStartsAtUtc {timestamp} NOT NULL,
            Venue {venue} NOT NULL,
            IssuedAtUtc {timestamp} NOT NULL
            """, "HearingId", "ResidentId");
        await CreateTableAsync("MediationHearingChanges", $"""
            Id {uuid} NOT NULL PRIMARY KEY,
            HearingId {uuid} NOT NULL REFERENCES MediationHearings (Id),
            OfficerId int NOT NULL REFERENCES Officers (OfficerId),
            Action {label} NOT NULL,
            ChangedAtUtc {timestamp} NOT NULL,
            StartsAtUtc {timestamp} NOT NULL,
            Venue {venue} NOT NULL,
            Outcome {note} NULL,
            SummonsId {uuid} NULL REFERENCES MediationSummons (Id)
            """, "HearingId", "OfficerId", "SummonsId");
        await transaction.CommitAsync();
    }

    private Task CreateTableAsync(string table, string columns, params string[] indexedColumns)
    {
        // All identifiers, types and column definitions are fixed application constants.
        var indexes = string.Join(Environment.NewLine, indexedColumns.Select(column =>
            $"CREATE INDEX {(db.Database.IsSqlite() ? "IF NOT EXISTS " : "")}IX_{table}_{column} ON {table} ({column});"));
        var sql = db.Database.IsSqlServer()
            ? $"IF OBJECT_ID(N'dbo.{table}', N'U') IS NULL BEGIN CREATE TABLE dbo.{table} ({columns}); {indexes} END;"
            : $"CREATE TABLE IF NOT EXISTS {table} ({columns}); {indexes}";
        return db.Database.ExecuteSqlRawAsync(sql);
    }
}
