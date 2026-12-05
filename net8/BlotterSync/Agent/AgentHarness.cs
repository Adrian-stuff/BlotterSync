using System.Text.Json;

namespace BlotterSync.Agent;

/// <summary>
/// Runs a bounded, reviewable agent loop: plan, read the scoped source, retrieve related records,
/// generate a draft, validate it and, when validation fails, ask the model for one repair.
/// Every step is published live and kept with the run; the prompt log is kept for review.
/// </summary>
public sealed partial class AgentHarness(AgentStore store, AgentTools tools, OpenAiAgent model, CodexAgent codex,
    ILogger<AgentHarness> logger, IConfiguration? config = null, ChatGptAuth? chatgpt = null)
{
    private static readonly SemaphoreSlim Slots = new(2, 2);
    public const int MaxAttempts = 2;
    // An officer who connected their own ChatGPT account uses it ahead of the server's provider.
    private int? officer;
    private bool personal;
    public string Mode => personal ? "chatgpt" : codex.Enabled ? "codex" : model.Enabled ? "openai" : "local";
    public string? Model => personal ? null : codex.Enabled ? codex.Model : model.Enabled ? model.Model : null;

    /// <summary>Selects the provider for this officer. Call before reading Mode, models or running anything.</summary>
    public async Task UseOfficerAsync(int officerId, CancellationToken ct)
    {
        if (officer == officerId) return;
        personal = chatgpt is not null && await chatgpt.IsConnectedAsync(officerId, ct);
        officer = officerId;
    }

    /// <summary>The officer's ChatGPT credentials and model for a model call, or null when the server's provider is used.</summary>
    private async Task<(ChatGptTarget? Target, string? Model)> PersonalAsync(string? chosen, CancellationToken ct)
    {
        if (!personal || chatgpt is null || officer is not int id) return (null, chosen);
        var target = new ChatGptTarget(chatgpt, await chatgpt.SessionAsync(id, ct));
        return (target, chosen ?? await chatgpt.DefaultModelAsync(id, ct));
    }
    public int RetrievalLimit => Math.Clamp(config?.GetValue<int?>("AI:RetrievalTopK") ?? 3, 0, AgentTools.MaxHits);
    public bool KeepsPromptLog => config?.GetValue<bool?>("AI:PromptLog") ?? true;

    public static void ValidateRequest(AgentRequest request)
    {
        if (request.Workflow == "incident_summary" && request.RecordId is null)
            throw new AgentFailure("Select an incident to summarize.");
        if (request.Workflow == "intake_draft" && (string.IsNullOrWhiteSpace(request.Notes) || request.RecordId is not null))
            throw new AgentFailure("Enter intake notes without an existing record reference.");
    }

    public async Task<AgentView> RunAsync(AgentRequest request, int officerId, bool isAdmin, CancellationToken ct,
        Action<AgentStep>? onStep = null, bool chatActionDraft = false, bool reuseSlot = false)
    {
        ValidateRequest(request);
        await UseOfficerAsync(officerId, ct);
        var run = new AgentRun { OfficerId = officerId, Workflow = chatActionDraft ? "chat_intake_draft" : request.Workflow, RecordId = request.RecordId, SourceNotes = request.Workflow == "intake_draft" ? request.Notes : null, Mode = Mode };
        store.Runs.Add(run);
        await store.SaveChangesAsync(ct);
        var trace = new AgentTrace(onStep, KeepsPromptLog);
        var entered = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            if (!reuseSlot)
            {
                entered = await Slots.WaitAsync(TimeSpan.FromSeconds(2), timeout.Token);
                if (!entered) throw new AgentFailure("The assistant is busy. Try again in a moment.");
            }
            var chosen = await ResolveModelAsync(request.Model, timeout.Token);
            var (target, personalModel) = await PersonalAsync(chosen, timeout.Token);
            trace.Step("plan", "plan", Plan(request, run.Mode, personalModel ?? chosen));
            trace.Log("system", $"instructions@{AgentDraft.Version}", run.Mode == "local"
                ? "Local extraction: no model is called. Retrieval and validation still run." : AgentDraft.Instructions);

            IncidentSource? source = null;
            trace.Begin();
            if (request.RecordId is int recordId)
            {
                source = await tools.ReadIncidentAsync(recordId, officerId, isAdmin, timeout.Token)
                    ?? throw new AgentFailure("The selected incident is not available to you.");
                if (source.Narrative.Length > 12000) throw new AgentFailure("This narrative exceeds the assistant context limit. Use a shorter intake excerpt.");
                trace.Step("read", "read_incident", $"Read {source.TrackingNumber} within your record access.");
            }
            var categories = await tools.CategoriesAsync(timeout.Token);
            trace.Step("read", "list_categories", $"Loaded {categories.Length} incident categories.");

            var query = source is null ? request.Notes : $"{source.Category} {source.Location} {source.Narrative}";
            var references = await tools.SearchSimilarAsync(query, officerId, isAdmin, request.RecordId, RetrievalLimit, timeout.Token);
            trace.Step("retrieve", "search_similar_incidents", RetrievalLimit == 0
                ? "Retrieval is turned off on this server."
                : references.Length == 0 ? "No related records matched within your access."
                : $"Ranked {references.Length} related record(s) by keyword relevance (BM25). Context only, not cited.",
                references);

            var evidence = new AgentEvidence(request, source, categories, references);
            var locationEvidence = source?.Location ?? request.Notes;
            AgentResult? result = null;
            for (var attempt = 1; result is null; attempt++)
            {
                trace.Attempts = attempt;
                trace.Begin();
                var draft = run.Mode switch
                {
                    "codex" => await codex.RunAsync(evidence, trace, timeout.Token, chosen),
                    "openai" or "chatgpt" => await model.RunAsync(evidence, tools, officerId, isAdmin, trace, timeout.Token, personalModel ?? chosen, target),
                    _ => LocalDraft(request, source, references, categories, trace)
                };
                trace.Begin();
                try
                {
                    ValidateResult(draft, request.RecordId, categories, locationEvidence);
                    result = draft;
                }
                catch (AgentValidationFailure failure) when (attempt < MaxAttempts && run.Mode != "local")
                {
                    trace.Step("validate", "validate_draft", $"{failure.Message} Asking the model to repair the draft.", outcome: "retry");
                    trace.Log("harness", "validation", failure.Message);
                    evidence = evidence with { Repair = new(JsonSerializer.Serialize(draft, AgentJson.Options), failure.Message) };
                    continue;
                }
                catch (AgentValidationFailure failure)
                {
                    trace.Step("validate", "validate_draft", failure.Message, outcome: "failed");
                    trace.Log("harness", "validation", failure.Message);
                    throw;
                }
            }
            trace.Step("validate", "validate_draft", "Checked required fields, category and source references. Ready for officer review.");
            run.ResultJson = JsonSerializer.Serialize(result, AgentJson.Options);
            run.Status = chatActionDraft ? "drafted" : "needs_review";
        }
        catch (OperationCanceledException)
        {
            run.Status = "cancelled";
            run.Error = ct.IsCancellationRequested ? "The request was cancelled." : "The assistant timed out after 60 seconds. Retry with shorter notes.";
        }
        catch (AgentFailure ex) { run.Status = "failed"; run.Error = ex.Message; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or HttpRequestException)
        {
            run.Status = "failed";
            run.Error = "The assistant could not produce a valid draft. Check the connection or review the incident manually.";
            logger.LogWarning("Agent run {RunId} failed with {ErrorType}.", run.Id, ex.GetType().Name);
        }
        finally
        {
            if (entered) Slots.Release();
            if (run.Error is not null) trace.Log("harness", "error", run.Error);
            run.StepsJson = JsonSerializer.Serialize(trace.Steps, AgentJson.Options);
            run.TranscriptJson = KeepsPromptLog ? JsonSerializer.Serialize(trace.PromptLog, AgentJson.Options) : null;
            run.Attempts = trace.Attempts;
            run.CompletedAt = DateTime.UtcNow;
            // Preserve the audit entry even if the browser has disconnected.
            await store.SaveChangesAsync(CancellationToken.None);
        }
        return View(run);
    }

    private string Plan(AgentRequest request, string mode, string? chosen)
    {
        var generator = mode switch { "codex" => $"draft with local Codex ({chosen ?? codex.Model ?? "default model"})",
            "chatgpt" => $"draft with your ChatGPT account ({chosen}, may call read-only tools)", "openai" => $"draft with {chosen ?? model.Model} (may call read-only tools)", _ => "extract a draft locally without a model" };
        var source = request.Workflow == "incident_summary" ? "read the selected incident" : "read the intake notes";
        var retrieve = RetrievalLimit == 0 ? "skip retrieval" : $"retrieve up to {RetrievalLimit} related records";
        var repair = mode == "local" ? "validate" : "validate and repair once if needed";
        return $"Plan: {source} → load categories → {retrieve} → {generator} → {repair} → hand to you for review.";
    }

    public static void ValidateResult(AgentResult result, int? recordId, string[] categories, string locationEvidence)
    {
        if (string.IsNullOrWhiteSpace(result.Title) || result.Title.Length > 200 ||
            string.IsNullOrWhiteSpace(result.Summary) || result.Summary.Length > 8000 ||
            result.Location is null || result.Location.Length > 255 || result.SuggestedCategory is null ||
            result.MissingInformation is null || result.NextSteps is null || result.SourceRecordIds is null ||
            result.MissingInformation.Length > 12 || result.NextSteps.Length > 12 ||
            result.MissingInformation.Concat(result.NextSteps).Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 1000))
            throw new AgentValidationFailure("The draft did not pass structure validation.");
        if (result.SuggestedCategory != "" && !categories.Contains(result.SuggestedCategory, StringComparer.Ordinal))
            throw new AgentValidationFailure("The draft suggested an unknown incident category.");
        if (result.Location != "" && !locationEvidence.Contains(result.Location, StringComparison.OrdinalIgnoreCase))
            throw new AgentValidationFailure("The draft introduced an unsupported location.");
        if (recordId is int id ? result.SourceRecordIds.Length != 1 || result.SourceRecordIds[0] != id : result.SourceRecordIds.Length != 0)
            throw new AgentValidationFailure("The draft contained invalid source references.");
    }

    private static AgentResult LocalDraft(AgentRequest request, IncidentSource? source,
        IReadOnlyList<RetrievedPassage> references, string[] categories, AgentTrace trace)
    {
        // Intake: suggest a category only when the strongest related records agree on it.
        var category = source?.Category ?? "";
        if (source is null && references.Count > 0)
        {
            var top = references.Where(r => r.Score >= references[0].Score * 0.6).GroupBy(r => r.Category)
                .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(r => r.Score)).First();
            if (top.Count() * 2 > references.Count(r => r.Score >= references[0].Score * 0.6) && categories.Contains(top.Key))
                category = top.Key;
        }
        trace.Step("generate", "local_extract", category != "" && source is null
            ? $"Extracted the supplied text without a model. Suggested \"{category}\" from related records."
            : "Extracted supplied text without a model. No facts were inferred.");
        var result = new AgentResult(source is null ? "Intake notes for review" : $"Incident brief · {source.TrackingNumber}",
            source?.Narrative ?? request.Notes.Trim(), category, source?.Location ?? "",
            source is null ? ["Confirm the incident date and time.", "Confirm the exact location.", "Verify the involved parties and any witnesses."]
                : ["Verify the narrative with the reporting party.", "Confirm whether supporting evidence or witness statements are available."],
            ["Check the draft against the original account.", "Record only details verified by the desk officer."],
            source is null ? [] : [source.RecordId]);
        trace.Log("assistant", "local_extract", JsonSerializer.Serialize(result, AgentJson.Options));
        return result;
    }

    public static AgentView View(AgentRun r) => new(r.Id, r.Workflow, r.RecordId, r.Status, r.Mode, r.CreatedAt,
        r.ReviewedAt, r.Error,
        r.ResultJson is null ? null : JsonSerializer.Deserialize<AgentResult>(r.ResultJson, AgentJson.Options),
        JsonSerializer.Deserialize<List<AgentStep>>(r.StepsJson, AgentJson.Options) ?? [], r.SourceNotes,
        r.CompletedAt, r.Attempts, r.TranscriptJson is not null);

    public static AgentRunExport Export(AgentRun r) => new(View(r), r.OfficerId, Read<TranscriptEntry>(r.TranscriptJson),
        r.Workflow == "chat" ? Read<ChatMessage>(r.MessagesJson) : null);
}
