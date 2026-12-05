using BlotterSync.Audit;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BlotterSync.Agent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Controllers;

[ApiController, Authorize(Policy = "BlotterStaff"), Authorize(Policy = "StaffAccount"), Route("api/agent")]
public sealed class AgentController(AgentHarness harness, AgentStore store, ChatGptAuth chatgpt, ChatIncidentActions incidentActions) : ControllerBase
{
    private const int ExportLimit = 500;
    private int OfficerId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private bool IsAdmin => User.IsInRole("Admin");

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        await harness.UseOfficerAsync(OfficerId, ct);
        return Ok(new { mode = harness.Mode, model = harness.Model,
        models = await ModelsOrDefaultAsync(ct),
        chatgpt = await chatgpt.StatusAsync(OfficerId, ct),
        description = harness.Mode switch
        {
            "chatgpt" => "Your ChatGPT account is connected. AI drafts and Desk Chat use your own ChatGPT plan.",
            "codex" => "Local Codex is configured. Drafts use the server user's ChatGPT sign-in and require review.",
            "openai" => "OpenAI is configured. Drafts require review.",
            _ => "Local assistance. Configure Codex or an OpenAI API key to enable AI summaries."
        },
        maxTurns = harness.Mode == "local" ? 0 : AgentChatLoop.MaxToolCalls, timeoutSeconds = 60,
        maxAttempts = harness.Mode == "local" ? 1 : AgentHarness.MaxAttempts,
        retrievalTopK = harness.RetrievalLimit, promptLog = harness.KeepsPromptLog, canExportAll = IsAdmin });
    }

    // The workspace loads this status on sign-in, so a model-list problem must not block it.
    private async Task<IReadOnlyList<AgentModelOption>> ModelsOrDefaultAsync(CancellationToken ct)
    {
        try { return await harness.ModelsAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    [AuditOperation("Create", "AgentRun", ResultId = "Id")]
    [HttpPost("runs"), EnableRateLimiting("agent")]
    public async Task<IActionResult> Run(AgentRequest request, CancellationToken ct)
    {
        try { return Ok(await harness.RunAsync(request, OfficerId, IsAdmin, ct)); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>
    /// Same run as POST /runs, streamed as newline-delimited JSON: one {"type":"step"} line per step as it
    /// happens, then a {"type":"run"} line with the persisted run.
    /// </summary>
    [AuditOperation("Create", "AgentRun")]
    [HttpPost("runs/stream"), EnableRateLimiting("agent")]
    public async Task<IActionResult> Stream(AgentRequest request, CancellationToken ct)
    {
        try { AgentHarness.ValidateRequest(request); await harness.UseOfficerAsync(OfficerId, ct); await harness.ResolveModelAsync(request.Model, ct); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
        return await StreamAsync(onStep => harness.RunAsync(request, OfficerId, IsAdmin, HttpContext.RequestAborted, onStep), "run");
    }

    // Streams steps as NDJSON while the work runs, then one final line of the given type with its result.
    private async Task<IActionResult> StreamAsync<T>(Func<Action<AgentStep>, Task<T>> start, string resultType)
    {
        var ct = HttpContext.RequestAborted;
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Accel-Buffering"] = "no";

        var channel = Channel.CreateUnbounded<object>(new() { SingleReader = true });
        var work = start(step => channel.Writer.TryWrite(new { type = "step", step }));
        _ = work.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) channel.Writer.TryWrite(new Dictionary<string, object?> { ["type"] = resultType, [resultType] = t.Result });
            else if (t.Exception?.GetBaseException() is AgentFailure failure) channel.Writer.TryWrite(new { type = "error", error = failure.Message });
            else if (t.IsFaulted) channel.Writer.TryWrite(new { type = "error", error = "The assistant stopped unexpectedly. Try again." });
            channel.Writer.TryComplete();
        }, TaskScheduler.Default);
        try
        {
            await foreach (var message in channel.Reader.ReadAllAsync(ct))
            {
                await Response.WriteAsync(JsonSerializer.Serialize(message, AgentJson.Options) + "\n", Encoding.UTF8, ct);
                await Response.Body.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        // The run is persisted (as cancelled if the client left) before the request ends.
        try { await work; }
        catch (AgentFailure) { } // Already sent to the client as an error line.
        return new EmptyResult();
    }

    [AuditOperation("Read", "AgentRun")]
    [HttpGet("runs")]
    public async Task<IActionResult> Runs(CancellationToken ct)
        => Ok((await store.Runs.AsNoTracking().Where(r => r.OfficerId == OfficerId && r.Workflow != "chat" && r.Workflow != "chat_intake_draft")
            .OrderByDescending(r => r.CreatedAt).Take(50).ToListAsync(ct)).Select(AgentHarness.View));

    /// <summary>Sends one chat message and returns the conversation. Starts a conversation when no id is given.</summary>
    [AuditOperation("Create", "AgentChatMessage", ResultId = "Id")]
    [HttpPost("chat"), EnableRateLimiting("agent")]
    public async Task<IActionResult> Chat(AgentChatRequest request, CancellationToken ct)
    {
        try { return Ok(await harness.ChatAsync(request, OfficerId, IsAdmin, ct, incidentActions: incidentActions)); }
        catch (AgentNotFound) { return NotFound(); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Chat turn streamed as NDJSON: step lines, then {"type":"chat","chat":…}.</summary>
    [AuditOperation("Create", "AgentChatMessage")]
    [HttpPost("chat/stream"), EnableRateLimiting("agent")]
    public async Task<IActionResult> ChatStream(AgentChatRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message)) return BadRequest(new { error = "Enter a message." });
        try { await harness.UseOfficerAsync(OfficerId, ct); await harness.ResolveModelAsync(request.Model, ct); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
        if (request.ConversationId is { } id && !await store.Runs.AnyAsync(r => r.Id == id && r.OfficerId == OfficerId && r.Workflow == "chat", ct))
            return NotFound();
        if (request.ConversationId is null && request.RecordId is int recordId
            && await HttpContext.RequestServices.GetRequiredService<AgentTools>().ReadIncidentAsync(recordId, OfficerId, IsAdmin, ct) is null)
            return BadRequest(new { error = "The selected incident is not available to you." });
        return await StreamAsync(onStep => harness.ChatAsync(request, OfficerId, IsAdmin, HttpContext.RequestAborted, onStep, incidentActions), "chat");
    }

    [AuditOperation("Read", "AgentChat")]
    [HttpGet("chats")]
    public async Task<IActionResult> Chats(CancellationToken ct)
        => Ok((await store.Runs.AsNoTracking().Where(r => r.OfficerId == OfficerId && r.Workflow == "chat")
            .OrderByDescending(r => r.CompletedAt ?? r.CreatedAt).Take(30).ToListAsync(ct))
            .Select(AgentHarness.ChatView).Select(c => new { c.Id, c.Title, c.Mode, c.Status, c.CreatedAt, c.UpdatedAt, c.RecordId, messageCount = c.Messages.Count }));

    [AuditOperation("Read", "AgentChat", "id")]
    [HttpGet("chats/{id}")]
    public async Task<IActionResult> GetChat(string id, CancellationToken ct)
    {
        var run = await store.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.OfficerId == OfficerId && r.Workflow == "chat", ct);
        return run is null ? NotFound() : Ok(AgentHarness.ChatView(run));
    }

    /// <summary>Downloads runs with their process and prompt logs. Administrators may export every officer's runs.</summary>
    [AuditOperation("Export", "AgentRun")]
    [HttpGet("runs/export")]
    public async Task<IActionResult> Export([FromQuery] string format = "markdown", [FromQuery] string scope = "mine",
        [FromQuery] DateTime? since = null, CancellationToken ct = default)
    {
        if (scope is not ("mine" or "all")) return BadRequest(new { error = "Scope must be mine or all." });
        if (scope == "all" && !IsAdmin) return Forbid();
        var query = store.Runs.AsNoTracking();
        if (scope == "mine") query = query.Where(r => r.OfficerId == OfficerId);
        if (since is { } from) query = query.Where(r => r.CreatedAt >= from.ToUniversalTime());
        var runs = (await query.OrderByDescending(r => r.CreatedAt).Take(ExportLimit).ToListAsync(ct)).Select(AgentHarness.Export).ToList();
        return File(runs, format, $"blottersync-agent-{scope}-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
    }

    [AuditOperation("Export", "AgentRun", "id")]
    [HttpGet("runs/{id}/export")]
    public async Task<IActionResult> ExportOne(string id, [FromQuery] string format = "markdown", CancellationToken ct = default)
    {
        var run = await store.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && (r.OfficerId == OfficerId || IsAdmin), ct);
        return run is null ? NotFound() : File([AgentHarness.Export(run)], format, $"blottersync-agent-run-{run.Id}");
    }

    private IActionResult File(List<AgentRunExport> runs, string format, string name) => format switch
    {
        "markdown" or "md" => File(Encoding.UTF8.GetBytes(AgentExport.Markdown(runs, DateTime.UtcNow)), "text/markdown; charset=utf-8", name + ".md"),
        "jsonl" => File(Encoding.UTF8.GetBytes(AgentExport.JsonLines(runs)), "application/x-ndjson; charset=utf-8", name + ".jsonl"),
        "json" => File(JsonSerializer.SerializeToUtf8Bytes(runs, AgentJson.Options), "application/json", name + ".json"),
        _ => BadRequest(new { error = "Format must be markdown, jsonl or json." })
    };

    [AuditOperation("Read", "AgentRun", "id")]
    [HttpGet("runs/{id}")]
    public async Task<IActionResult> Get(string id, CancellationToken ct)
    {
        var run = await store.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.OfficerId == OfficerId, ct);
        return run is null ? NotFound() : Ok(AgentHarness.View(run));
    }

    [AuditOperation("Update", "AgentRun", "id")]
    [HttpPost("runs/{id}/review")]
    public async Task<IActionResult> Review(string id, AgentReview review, CancellationToken ct)
    {
        var updated = await store.Runs.Where(r => r.Id == id && r.OfficerId == OfficerId && r.Status == "needs_review")
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, review.Decision).SetProperty(r => r.ReviewedAt, DateTime.UtcNow), ct);
        if (updated == 0)
        {
            var exists = await store.Runs.AnyAsync(r => r.Id == id && r.OfficerId == OfficerId, ct);
            return exists ? Conflict(new { error = "This draft has already been reviewed or is not ready for review." }) : NotFound();
        }
        return await Get(id, ct);
    }
}
