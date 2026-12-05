using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace BlotterSync.Agent;

public sealed class AgentRequest
{
    [Required, RegularExpression("^(incident_summary|intake_draft)$")]
    public string Workflow { get; set; } = "incident_summary";
    public int? RecordId { get; set; }
    [StringLength(6000)] public string Notes { get; set; } = "";
    /// <summary>Optional model from GET /api/agent/status models; empty uses the server default.</summary>
    [StringLength(100)] public string? Model { get; set; }
}

public sealed record AgentResult(string Title, string Summary, string SuggestedCategory,
    string Location, string[] MissingInformation, string[] NextSteps, int[] SourceRecordIds);

/// <summary>A record found by retrieval. Context only: never a citation in the draft.</summary>
public sealed record RetrievedPassage(int RecordId, string TrackingNumber, string Category, string Status,
    double Score, string Excerpt);

/// <summary>
/// One visible step of a run. Phase groups steps into plan, retrieve, read, generate, validate and repair.
/// Older stored steps have no phase, duration or hits; those properties are then null.
/// </summary>
public sealed record AgentStep(string Tool, string Detail, DateTime At, string? Phase = null,
    int? DurationMs = null, IReadOnlyList<RetrievedPassage>? Hits = null, string? Outcome = null, int? Turn = null);

/// <summary>One entry of a run's prompt log: what was sent to and returned by the model and tools.</summary>
public sealed record TranscriptEntry(string Role, string Name, string Content, DateTime At);

public sealed record AgentView(string Id, string Workflow, int? RecordId, string Status,
    string Mode, DateTime CreatedAt, DateTime? ReviewedAt, string? Error,
    AgentResult? Result, IReadOnlyList<AgentStep> Steps, string? SourceNotes,
    DateTime? CompletedAt = null, int Attempts = 0, bool HasPromptLog = false);

public sealed record AgentRunExport(AgentView Run, int OfficerId, IReadOnlyList<TranscriptEntry> PromptLog,
    IReadOnlyList<ChatMessage>? Messages = null);

public sealed class AgentChatRequest
{
    public string? ConversationId { get; set; }
    public Guid? MessageId { get; set; }
    /// <summary>Optional incident the conversation is about. Only used when a conversation starts.</summary>
    public int? RecordId { get; set; }
    [Required, StringLength(2000, MinimumLength = 1)] public string Message { get; set; } = "";
    /// <summary>Optional model from GET /api/agent/status models; empty uses the server default.</summary>
    [StringLength(100)] public string? Model { get; set; }
}
/// <summary>A model the officer may pick. Id null means the provider's default.</summary>
public sealed record AgentModelOption(string? Id, string Label, string? Description = null);
public sealed record ChatCitation(int RecordId, string TrackingNumber);
/// <summary>One lookup from an earlier chat turn, as the officer saw it in the process.</summary>
public sealed record ChatLookup(int Turn, string Tool, string Detail);
/// <summary>What a conversation carries between turns: recent lookups and the records they found, newest first.</summary>
public sealed record ChatMemory(IReadOnlyList<ChatLookup> Lookups, IReadOnlyList<int> RecordIds)
{
    public const int MaxLookups = 20;
    public const int MaxRecords = 80;
    public static readonly ChatMemory Empty = new([], []);
}
public sealed record ChatMessage(string Role, string Content, DateTime At, IReadOnlyList<ChatCitation>? Citations = null, Guid? MessageId = null,
    Guid? IntakeId = null, string? IntakeMode = null);
public sealed record ChatReply(string Answer, int[] CitedRecordIds);
public sealed record AgentChatView(string Id, string Title, string Mode, string Status, DateTime CreatedAt,
    DateTime? UpdatedAt, int? RecordId, string? Error, IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<AgentStep> Steps, bool HasPromptLog, IReadOnlyList<ChatIncidentActionView>? Actions = null);

public sealed class AgentReview
{
    [Required, RegularExpression("^(accepted|rejected)$")]
    public string Decision { get; set; } = "";
}
public class AgentFailure(string message) : Exception(message);
/// <summary>The draft parsed but broke a rule. The harness may ask the model to repair it.</summary>
public sealed class AgentValidationFailure(string message) : AgentFailure(message);
public static class AgentJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
}
