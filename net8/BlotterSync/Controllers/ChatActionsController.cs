using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using BlotterSync.Agent;
using BlotterSync.Audit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BlotterSync.Controllers;

[ApiController, Authorize(Policy = "BlotterStaff"), Authorize(Policy = "StaffAccount"), Route("api/agent")]
public sealed class ChatActionsController(ChatIncidentActions actions) : ControllerBase
{
    private int OfficerId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("action-mode")]
    public async Task<ChatActionPreference> Mode(CancellationToken ct)
        => new(await actions.ModeAsync(OfficerId, ct));

    [HttpPut("action-mode"), AuditOperation("Update", "DeskChatActionMode")]
    public Task<IActionResult> SetMode(ChatActionPreference preference, CancellationToken ct)
        => RunAsync(async () =>
        {
            await actions.SetModeAsync(OfficerId, preference.Mode, ct);
            return preference;
        });

    [HttpGet("chats/{id}/actions"), AuditOperation("Read", "DeskChatAction", "id")]
    public Task<IActionResult> List(string id, CancellationToken ct)
        => RunAsync(() => actions.ListAsync(id, OfficerId, ct));

    [HttpPost("actions/incident-report"), EnableRateLimiting("agent")]
    [AuditOperation("Create", "DeskChatAction", ResultId = "Id")]
    public Task<IActionResult> Propose(ChatIncidentRequest request, CancellationToken ct)
        => RunAsync(() => actions.ProposeAsync(request, OfficerId, ct));

    [HttpPost("actions/{id:guid}/decision"), AuditOperation("Update", "DeskChatAction", "id")]
    public Task<IActionResult> Decide(Guid id, ChatActionDecision body, CancellationToken ct)
        => RunAsync(() => actions.DecideAsync(id, OfficerId, body.Decision, ct));

    private async Task<IActionResult> RunAsync<T>(Func<Task<T>> operation)
    {
        try { return Ok(await operation()); }
        catch (AgentNotFound) { return NotFound(); }
        catch (ChatActionForbidden) { return Forbid(); }
        catch (ChatActionConflict ex) { return Conflict(new { error = ex.Message }); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
    }
}

public sealed record ChatActionDecision([Required, RegularExpression("^(approve|reject|retry)$")] string Decision);
