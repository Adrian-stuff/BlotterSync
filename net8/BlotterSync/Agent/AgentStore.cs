using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Agent;

// Kept separate from cloud-synced incident entities. A review does not mutate a blotter.
public sealed class AgentRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int OfficerId { get; set; }
    public string Workflow { get; set; } = "";
    public int? RecordId { get; set; }
    public string Status { get; set; } = "running";
    public string Mode { get; set; } = "local";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }
    public string? Error { get; set; }
    public string? SourceNotes { get; set; }
    public string? ResultJson { get; set; }
    public string StepsJson { get; set; } = "[]";
    /// <summary>Prompt log: instructions version, evidence sent, tool calls and the model's final output text.</summary>
    public string? TranscriptJson { get; set; }
    public int Attempts { get; set; }
    public DateTime? CompletedAt { get; set; }
    /// <summary>Chat conversations only: the visible user and assistant messages.</summary>
    public string? MessagesJson { get; set; }
    /// <summary>Lookups and records found in earlier chat turns, carried into the next turn.</summary>
    public string? MemoryJson { get; set; }
}
public sealed class AgentStore(DbContextOptions<AgentStore> options) : DbContext(options)
{
    public DbSet<AgentRun> Runs => Set<AgentRun>();
    public DbSet<ChatGptAccount> ChatGptAccounts => Set<ChatGptAccount>();
    internal DbSet<ChatActionSettings> ChatActionSettings => Set<ChatActionSettings>();
    internal DbSet<ChatIncidentAction> ChatIncidentActions => Set<ChatIncidentAction>();
    internal DbSet<ChatActionEvent> ChatActionEvents => Set<ChatActionEvent>();
    // Additive upgrade for audit stores created before intake source snapshots and prompt logs.
    // Existing runs are retained; older runs correctly have no source snapshot or prompt log.
    private static readonly (string Name, string Type)[] AddedColumns =
    [
        (nameof(AgentRun.SourceNotes), "TEXT NULL"), (nameof(AgentRun.TranscriptJson), "TEXT NULL"),
        (nameof(AgentRun.Attempts), "INTEGER NOT NULL DEFAULT 0"), (nameof(AgentRun.CompletedAt), "TEXT NULL"),
        (nameof(AgentRun.MessagesJson), "TEXT NULL"),
        (nameof(AgentRun.MemoryJson), "TEXT NULL")
    ];
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await Database.EnsureCreatedAsync(ct);
        var connection = Database.GetDbConnection();
        var openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere) await Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info('Runs');";
            var existing = new HashSet<string>(StringComparer.Ordinal);
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct)) existing.Add(reader.GetString(1));
            }
            foreach (var (name, type) in AddedColumns.Where(c => !existing.Contains(c.Name)))
                await Database.ExecuteSqlRawAsync($"ALTER TABLE \"Runs\" ADD COLUMN \"{name}\" {type};", ct);
            // Stores created before officers could connect their own ChatGPT account.
            await Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "ChatGptAccounts" (
                    "OfficerId" INTEGER NOT NULL CONSTRAINT "PK_ChatGptAccounts" PRIMARY KEY,
                    "AccountId" TEXT NOT NULL, "Email" TEXT NULL, "Plan" TEXT NULL,
                    "AccessToken" TEXT NOT NULL, "RefreshToken" TEXT NOT NULL,
                    "ExpiresAt" TEXT NOT NULL, "ConnectedAt" TEXT NOT NULL, "RefreshedAt" TEXT NULL);
                """, ct);
            await Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "ChatActionSettings" (
                    "OfficerId" INTEGER NOT NULL PRIMARY KEY, "Mode" TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS "ChatIncidentActions" (
                    "Id" TEXT NOT NULL PRIMARY KEY, "OfficerId" INTEGER NOT NULL,
                    "ConversationId" TEXT NOT NULL, "RequestHash" TEXT NOT NULL,
                    "Mode" TEXT NOT NULL, "Status" TEXT NOT NULL,
                    "CategoryId" INTEGER NOT NULL, "Category" TEXT NOT NULL,
                    "IncidentDate" TEXT NOT NULL, "Location" TEXT NOT NULL, "Narrative" TEXT NOT NULL,
                    "RecordId" INTEGER NULL, "Error" TEXT NULL, "CreatedAt" TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS "IX_ChatIncidentActions_OfficerId_ConversationId_CreatedAt"
                    ON "ChatIncidentActions" ("OfficerId", "ConversationId", "CreatedAt");
                CREATE TABLE IF NOT EXISTS "ChatActionEvents" (
                    "Id" TEXT NOT NULL PRIMARY KEY, "ActionId" TEXT NULL,
                    "OfficerId" INTEGER NOT NULL, "Mode" TEXT NOT NULL,
                    "Action" TEXT NOT NULL, "Outcome" TEXT NOT NULL, "At" TEXT NOT NULL);
                """, ct);
        }
        finally { if (openedHere) await Database.CloseConnectionAsync(); }
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<AgentRun>().HasIndex(r => new { r.OfficerId, r.CreatedAt });
        builder.Entity<ChatActionSettings>().HasKey(s => s.OfficerId);
        builder.Entity<ChatActionSettings>().Property(s => s.OfficerId).ValueGeneratedNever();
        builder.Entity<ChatIncidentAction>().HasIndex(a => new { a.OfficerId, a.ConversationId, a.CreatedAt });
        builder.Entity<ChatIncidentAction>().Ignore(a => a.TrackingNumber);
        builder.Entity<ChatActionEvent>();
        builder.Entity<ChatGptAccount>(account =>
        {
            account.HasKey(a => a.OfficerId);
            account.Property(a => a.OfficerId).ValueGeneratedNever();
        });
    }
}
