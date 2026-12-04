using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Audit;

internal sealed class AdministrativeAuditEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid OperationId { get; init; }
    public int ActorOfficerId { get; init; }
    public string Action { get; init; } = null!;
    public string Resource { get; init; } = null!;
    public string TargetId { get; init; } = null!;
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public string Outcome { get; init; } = null!;
    public int? StatusCode { get; init; }
}

internal sealed class AdministrativeAuditStore(DbContextOptions<AdministrativeAuditStore> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdministrativeAuditEvent>(entity =>
        {
            entity.ToTable("AdministrativeAuditEvents");
            entity.HasIndex(row => row.OperationId);
        });
    }

    public async Task InitializeAsync()
    {
        await Database.EnsureCreatedAsync();
        await Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER IF NOT EXISTS AdministrativeAuditEvents_NoUpdate
            BEFORE UPDATE ON AdministrativeAuditEvents
            BEGIN SELECT RAISE(ABORT, 'Administrative audit events are append-only'); END;
            CREATE TRIGGER IF NOT EXISTS AdministrativeAuditEvents_NoDelete
            BEFORE DELETE ON AdministrativeAuditEvents
            BEGIN SELECT RAISE(ABORT, 'Administrative audit events are append-only'); END;
            CREATE TRIGGER IF NOT EXISTS AdministrativeAuditEvents_NoReplace
            BEFORE INSERT ON AdministrativeAuditEvents
            WHEN EXISTS (SELECT 1 FROM AdministrativeAuditEvents WHERE Id = NEW.Id)
            BEGIN SELECT RAISE(ABORT, 'Administrative audit event already exists'); END;
            """);
    }

    public async Task AppendAsync(AdministrativeAuditEvent auditEvent)
    {
        var entry = Add(auditEvent);
        await SaveChangesAsync();
        entry.State = EntityState.Detached;
    }
}
