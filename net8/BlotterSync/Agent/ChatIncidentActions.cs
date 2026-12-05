using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;
using static BlotterSync.DTOs.BlotterRecordDTOs;

namespace BlotterSync.Agent;

public sealed record ChatActionPreference([Required, RegularExpression("^(manual|full)$")] string Mode);

public sealed record ChatIncidentRequest(
    Guid RequestId, [StringLength(32)] string? ConversationId,
    [Range(1, int.MaxValue, ErrorMessage = "Select an incident category.")] int CategoryId,
    DateTimeOffset? IncidentDate,
    [Required(ErrorMessage = "Enter the incident location."), StringLength(255)] string Location,
    [Required(ErrorMessage = "Enter the reported account."), StringLength(6000)] string Notes,
    [StringLength(100)] string? Model,
    [RegularExpression("^(manual|full)$")] string? Mode);

public sealed record ChatIncidentActionView(Guid Id, string ConversationId, string Mode, string Status,
    string Category, DateTimeOffset IncidentDate, string Location, string Narrative, int? RecordId,
    string? TrackingNumber, string? Error);

internal sealed class ChatActionSettings
{
    public int OfficerId { get; init; }
    public string Mode { get; set; } = ChatIncidentActions.Manual;
}

internal sealed class ChatIncidentAction
{
    public Guid Id { get; init; }
    public int OfficerId { get; init; }
    public string ConversationId { get; init; } = "";
    public string RequestHash { get; init; } = "";
    public string Mode { get; set; } = ChatIncidentActions.Manual;
    public string Status { get; set; } = "pending";
    public int CategoryId { get; init; }
    public string Category { get; init; } = "";
    public DateTime IncidentDate { get; init; }
    public string Location { get; init; } = "";
    public string Narrative { get; init; } = "";
    public int? RecordId { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    // The register's unique tracking number is also the durable receipt across database commits.
    public string TrackingNumber => $"BS-A-{Id:N}";

    public CreateBlotterRecordDTO Filing() => new()
    {
        CategoryId = CategoryId, IncidentDate = DateTime.SpecifyKind(IncidentDate, DateTimeKind.Utc),
        Location = Location, Narrative = Narrative
    };

    public ChatIncidentActionView View() => new(Id, ConversationId, Mode, Status, Category,
        Filing().IncidentDate, Location, Narrative, RecordId, RecordId is null ? null : TrackingNumber, Error);
}

internal sealed class ChatActionEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ActionId { get; init; }
    public int OfficerId { get; init; }
    public string Mode { get; init; } = "";
    public string Action { get; init; } = "create_incident_report";
    public string Outcome { get; init; } = "";
    public DateTime At { get; init; } = DateTime.UtcNow;
}

public sealed class ChatActionConflict(string message) : AgentFailure(message);
public sealed class ChatActionForbidden() : AgentFailure("An active staff account is required to file incidents.");

public sealed class ChatIncidentActions(AgentStore store, BlotterSyncContext blotters, BlotterRecordStorage storage,
    AgentHarness harness, ILogger<ChatIncidentActions> logger)
{
    public const string Manual = "manual";
    public const string Full = "full";

    public async Task<string> ModeAsync(int officerId, CancellationToken ct)
        => await store.ChatActionSettings.Where(s => s.OfficerId == officerId).Select(s => s.Mode).SingleOrDefaultAsync(ct) ?? Manual;

    public async Task SetModeAsync(int officerId, string mode, CancellationToken ct)
    {
        if (mode is not (Manual or Full)) throw new AgentFailure("Choose a valid action mode.");
        await using var transaction = await store.Database.BeginTransactionAsync(ct);
        await RequireStaffAsync(officerId, ct);
        var setting = await store.ChatActionSettings.FindAsync([officerId], ct);
        if (setting is null) store.ChatActionSettings.Add(new() { OfficerId = officerId, Mode = mode });
        else setting.Mode = mode;
        AddEvent(officerId, mode, "mode_changed", action: "set_action_mode");
        await store.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<ChatIncidentActionView>> ListAsync(string conversationId, int officerId, CancellationToken ct)
    {
        await RequireConversationAsync(conversationId, officerId, ct);
        return (await store.ChatIncidentActions.AsNoTracking()
            .Where(a => a.ConversationId == conversationId && a.OfficerId == officerId)
            .OrderBy(a => a.CreatedAt).ToListAsync(ct)).Select(a => a.View()).ToArray();
    }

    public Task<ChatIncidentActionView> ProposeAsync(ChatIncidentRequest request, int officerId, CancellationToken ct)
        => ProposeAsync(request, officerId, ct, reuseDraftSlot: false);

    internal async Task<ChatIncidentActionView> ProposeAsync(ChatIncidentRequest request, int officerId, CancellationToken ct, bool reuseDraftSlot)
    {
        var initialMode = request.Mode == Full && await ModeAsync(officerId, ct) == Full ? Full : Manual;
        var mode = initialMode;
        try
        {
            var role = await RequireStaffAsync(officerId, ct);
            if (request.RequestId == Guid.Empty) throw new AgentFailure("A request ID is required.");
            request = request with { Location = request.Location?.Trim() ?? "", Notes = request.Notes?.Trim() ?? "", IncidentDate = request.IncidentDate?.ToUniversalTime() };
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, AgentJson.Options)));
            var existing = await store.ChatIncidentActions.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.RequestId, ct);
            if (existing is not null)
            {
                if (existing.OfficerId == officerId) mode = existing.Mode;
                CheckRetry(existing, officerId, hash);
                return await ExecuteAsync(existing.Id, officerId, ct);
            }

            if (request.ConversationId is { } conversationId) await RequireConversationAsync(conversationId, officerId, ct);
            var account = new CreateBlotterRecordDTO
            {
                CategoryId = request.CategoryId, IncidentDate = request.IncidentDate?.UtcDateTime ?? default,
                Location = request.Location, Narrative = request.Notes
            };
            var validation = await ValidateFilingAsync(account, ct);
            if (validation is not null) throw new AgentFailure(validation);

            var draft = await harness.RunAsync(new() { Workflow = "intake_draft", Notes = request.Notes, Model = request.Model },
                officerId, role == "Admin", ct, chatActionDraft: true, reuseSlot: reuseDraftSlot);
            ct.ThrowIfCancellationRequested();
            if (draft.Result is null) throw new AgentFailure(draft.Error ?? "The incident draft could not be prepared.");

            await using (var transaction = await store.Database.BeginTransactionAsync(ct))
            {
                existing = await store.ChatIncidentActions.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.RequestId, ct);
                if (existing is not null)
                {
                    if (existing.OfficerId == officerId) mode = existing.Mode;
                    CheckRetry(existing, officerId, hash);
                }
                else
                {
                    // A mode change during drafting can require review, but cannot grant new authority to this request.
                    mode = initialMode == Full && await ModeAsync(officerId, ct) == Full ? Full : Manual;
                    var category = await blotters.Categories.Where(c => c.CategoryId == account.CategoryId)
                        .Select(c => c.Name).SingleOrDefaultAsync(ct) ?? throw new AgentFailure("Unknown incident category.");
                    // Unreviewed filing uses the officer's account verbatim, so model output cannot add facts.
                    var narrative = mode == Full ? account.Narrative : draft.Result.Summary.Trim();
                    var chatId = request.ConversationId;
                    if (chatId is null)
                    {
                        var chat = new AgentRun
                        {
                            OfficerId = officerId, Workflow = "chat", Mode = draft.Mode, Status = "open",
                            MessagesJson = JsonSerializer.Serialize(new ChatMessage[] { new("user", "Create an incident report.", DateTime.UtcNow) }, AgentJson.Options)
                        };
                        store.Runs.Add(chat);
                        chatId = chat.Id;
                    }
                    store.ChatIncidentActions.Add(new()
                    {
                        Id = request.RequestId, OfficerId = officerId, ConversationId = chatId, RequestHash = hash,
                        Mode = mode, Status = mode == Full ? "ready" : "pending", IncidentDate = account.IncidentDate,
                        CategoryId = account.CategoryId, Category = category, Location = account.Location, Narrative = narrative
                    });
                    AddEvent(officerId, mode, mode == Full ? "authorized" : "proposed", request.RequestId);
                    await store.SaveChangesAsync(ct);
                }
                await transaction.CommitAsync(ct);
            }
            return await ExecuteAsync(request.RequestId, officerId, ct);
        }
        catch (Exception ex)
        {
            DetachUncommittedActionChanges();
            LogFailure(officerId, mode, request.RequestId, ex);
            throw;
        }
    }

    internal async Task<ChatIncidentActionView?> ResumeAsync(Guid id, string conversationId, int officerId, CancellationToken ct)
    {
        if (!await store.ChatIncidentActions.AnyAsync(a => a.Id == id && a.ConversationId == conversationId && a.OfficerId == officerId, ct))
            return null;
        try { return await ExecuteAsync(id, officerId, ct); }
        catch (Exception ex)
        {
            DetachUncommittedActionChanges();
            LogFailure(officerId, await ModeAsync(officerId, CancellationToken.None), id, ex);
            throw;
        }
    }

    public async Task<ChatIncidentActionView> DecideAsync(Guid id, int officerId, string decision, CancellationToken ct)
    {
        var mode = Manual;
        try
        {
            await RequireStaffAsync(officerId, ct);
            await using (var transaction = await store.Database.BeginTransactionAsync(ct))
            {
                var action = await OwnActionAsync(id, officerId, ct);
                mode = action.Mode;
                var next = decision switch
                {
                    "approve" => "approved",
                    "reject" => "rejected",
                    "retry" => action.Status,
                    _ => throw new AgentFailure("Choose a valid decision.")
                };
                if (decision == "retry")
                {
                    if (action.Status is not ("approved" or "ready" or "filed"))
                        throw new ChatActionConflict("This report is no longer eligible to retry.");
                }
                else if (action.Status == "pending")
                {
                    action.Status = next;
                    AddEvent(officerId, mode, next, id);
                    await store.SaveChangesAsync(ct);
                }
                else if (action.Status != next && !(decision == "approve" && action.Status == "filed"))
                    throw new ChatActionConflict("This report already has a decision.");

                await transaction.CommitAsync(ct);
            }
            return await ExecuteAsync(id, officerId, ct);
        }
        catch (Exception ex)
        {
            LogFailure(officerId, mode, id, ex);
            throw;
        }
    }

    private async Task<ChatIncidentActionView> ExecuteAsync(Guid id, int officerId, CancellationToken ct)
    {
        // SQLite serializes decisions and preference changes here while the register insert is in progress.
        // An approval is committed before this step, so a crash after filing cannot reopen rejection.
        await using var transaction = await store.Database.BeginTransactionAsync(ct);
        var action = await OwnActionAsync(id, officerId, ct);
        if (action.Status is not ("ready" or "approved")) return action.View();

        await using var filingTransaction = await blotters.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await RequireStaffAsync(officerId, ct);
        var receipt = await blotters.BlotterRecords.AsNoTracking().SingleOrDefaultAsync(r => r.TrackingNumber == action.TrackingNumber, ct);
        if (receipt is not null)
        {
            if (receipt.DeskOfficerId != officerId) throw new ChatActionConflict("The filing receipt does not match this officer.");
            action.RecordId = receipt.RecordId;
            action.Status = "filed";
        }
        else if (action.Mode == Full && await ModeAsync(officerId, ct) != Full)
        {
            action.Mode = Manual;
            action.Status = "pending";
        }
        else
        {
            var filing = action.Filing();
            action.Error = await ValidateFilingAsync(filing, ct);
            if (action.Error is null && !await blotters.Categories.AnyAsync(c => c.CategoryId == action.CategoryId && c.Name == action.Category, ct))
                action.Error = "The proposed incident category has changed. Prepare a new report.";
            if (action.Error is not null) action.Status = "failed";
            else
            {
                var record = new BlotterRecord
                {
                    CategoryId = filing.CategoryId, IncidentDate = filing.IncidentDate, Location = filing.Location, Narrative = filing.Narrative
                };
                await storage.InsertPendingAsync(record, officerId, null, ct, action.TrackingNumber);
                action.RecordId = record.RecordId;
                action.Status = "filed";
            }
        }

        await filingTransaction.CommitAsync(ct);
        AddEvent(officerId, action.Mode, action.Status == "pending" ? "review_required" : action.Status, id);
        await store.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return action.View();
    }

    private async Task<string?> ValidateFilingAsync(CreateBlotterRecordDTO dto, CancellationToken ct)
    {
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(dto, new(dto), errors, validateAllProperties: true))
            return string.Join(" ", errors.Select(e => e.ErrorMessage));
        return await storage.ValidateReferencesAsync(dto, ct);
    }

    private async Task<string> RequireStaffAsync(int officerId, CancellationToken ct)
        => await blotters.Officers.Where(o => o.OfficerId == officerId && o.ActiveStatus == true && (o.Role == "Officer" || o.Role == "Admin"))
            .Select(o => o.Role).SingleOrDefaultAsync(ct) ?? throw new ChatActionForbidden();

    private async Task RequireConversationAsync(string conversationId, int officerId, CancellationToken ct)
    {
        if (!await store.Runs.AnyAsync(r => r.Id == conversationId && r.OfficerId == officerId && r.Workflow == "chat", ct))
            throw new AgentNotFound();
    }

    private async Task<ChatIncidentAction> OwnActionAsync(Guid id, int officerId, CancellationToken ct)
    {
        // A prior transaction in this request may have committed a decision. Read the current state under this lock.
        var tracked = store.ChatIncidentActions.Local.FirstOrDefault(a => a.Id == id);
        if (tracked is not null) store.Entry(tracked).State = EntityState.Detached;
        return await store.ChatIncidentActions.SingleOrDefaultAsync(a => a.Id == id && a.OfficerId == officerId, ct)
            ?? throw new AgentNotFound();
    }

    private static void CheckRetry(ChatIncidentAction action, int officerId, string hash)
    {
        if (action.OfficerId != officerId) throw new AgentNotFound();
        if (action.RequestHash != hash) throw new ChatActionConflict("This request ID is already associated with a different report.");
    }

    private void DetachUncommittedActionChanges()
    {
        // This store is shared with the chat harness, which still needs to save the conversation on failure.
        foreach (var entry in store.ChangeTracker.Entries().Where(e => e.Entity is ChatIncidentAction or ChatActionEvent))
            entry.State = EntityState.Detached;
    }

    private void AddEvent(int officerId, string mode, string outcome, Guid? id = null, string action = "create_incident_report")
        => store.ChatActionEvents.Add(new() { OfficerId = officerId, Mode = mode, Action = action, Outcome = outcome, ActionId = id });

    private void LogFailure(int officerId, string mode, Guid id, Exception error)
        => logger.LogWarning("Desk action {Action} {ActionId} by officer {OfficerId} in {ActionMode}: {Outcome}",
            "create_incident_report", id, officerId, mode, error.GetType().Name);
}
