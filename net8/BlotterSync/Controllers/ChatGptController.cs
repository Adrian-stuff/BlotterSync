using System.Security.Claims;
using BlotterSync.Agent;
using BlotterSync.Audit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlotterSync.Controllers;

/// <summary>
/// Lets an officer connect their own ChatGPT account so the assistant uses their ChatGPT plan.
/// Sign-in uses OpenAI's device-code page; tokens stay on the server and are never returned.
/// </summary>
[ApiController, Authorize(Policy = "BlotterStaff"), Route("api/agent/chatgpt")]
public sealed class ChatGptController(ChatGptAuth chatgpt) : ControllerBase
{
    private int OfficerId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await chatgpt.StatusAsync(OfficerId, ct));

    /// <summary>Starts a sign-in and returns the code to enter at the verification page.</summary>
    [AuditOperation("Create", "ChatGptSignIn")]
    [HttpPost("device"), Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("agent")]
    public async Task<IActionResult> Start(CancellationToken ct)
    {
        try { return Ok(await chatgpt.StartAsync(OfficerId, ct)); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
        catch (HttpRequestException) { return BadRequest(new { error = "BlotterSync could not reach OpenAI. Check the server's internet connection." }); }
    }

    /// <summary>Checks whether the sign-in finished. The browser calls this every few seconds while the code is shown.</summary>
    [HttpPost("device/poll")]
    public async Task<IActionResult> Poll(CancellationToken ct)
    {
        try { return Ok(await chatgpt.PollAsync(OfficerId, ct)); }
        catch (AgentFailure ex) { return BadRequest(new { error = ex.Message }); }
        catch (HttpRequestException) { return BadRequest(new { error = "BlotterSync could not reach OpenAI. Check the server's internet connection." }); }
    }

    [AuditOperation("Delete", "ChatGptSignIn")]
    [HttpDelete]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        await chatgpt.DisconnectAsync(OfficerId, ct);
        return NoContent();
    }
}
