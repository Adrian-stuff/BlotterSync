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
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'ChatThreads';";
            if (await command.ExecuteScalarAsync(ct) is not null)
                await ImportChatThreadsAsync(ct);
        }
        finally { if (openedHere) await Database.CloseConnectionAsync(); }
    }

    // The previous Desk Chat stored complete turns in ChatThreads. Keep that table and
    // import each conversation once, retaining its ID, owner, messages, and visible steps.
    private Task<int> ImportChatThreadsAsync(CancellationToken ct)
        => Database.ExecuteSqlRawAsync("""
            INSERT INTO Runs (Id, OfficerId, Workflow, RecordId, Status, Mode, CreatedAt, CompletedAt,
                              MessagesJson, StepsJson, Attempts)
            SELECT t.Id, t.OfficerId, 'chat', t.RecordId, 'completed',
                   COALESCE(json_extract(t.TurnsJson, '$[#-1].mode'), 'local'),
                   COALESCE(json_extract(t.TurnsJson, '$[0].at'), t.UpdatedAt), t.UpdatedAt,
                   (
                       SELECT json_group_array(json(message))
                       FROM (
                           SELECT turn.key AS turn_index, role.key AS role_index,
                                  json_object(
                                      'role', role.value,
                                      'content', CASE role.value WHEN 'user' THEN turn.value ->> '$.question'
                                                                    ELSE turn.value ->> '$.reply' END,
                                      'at', turn.value ->> '$.at',
                                      'citations', json(CASE role.value WHEN 'assistant' THEN
                                          (SELECT json_group_array(json_object('recordId', source.value, 'trackingNumber', 'Record ' || source.value))
                                           FROM json_each(turn.value, '$.sourceRecordIds') source)
                                          ELSE 'null' END)
                                  ) AS message
                           FROM json_each(t.TurnsJson) turn
                           CROSS JOIN json_each('["user","assistant"]') role
                           ORDER BY turn_index, role_index
                       )
                   ),
                   (
                       SELECT json_group_array(json(step))
                       FROM (
                           SELECT json_set(item.value, '$.turn', turn.key + 1) AS step
                           FROM json_each(t.TurnsJson) turn
                           CROSS JOIN json_each(turn.value, '$.steps') item
                           ORDER BY turn.key, item.key
                       )
                   ),
                   0
            FROM ChatThreads t
            WHERE json_valid(t.TurnsJson) AND json_array_length(t.TurnsJson) > 0
            ON CONFLICT(Id) DO NOTHING;
            """, ct);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<AgentRun>().HasIndex(r => new { r.OfficerId, r.CreatedAt });
        builder.Entity<ChatGptAccount>(account =>
        {
            account.HasKey(a => a.OfficerId);
            account.Property(a => a.OfficerId).ValueGeneratedNever();
        });
    }
}
