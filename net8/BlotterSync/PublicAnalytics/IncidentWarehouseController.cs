using BlotterSync.Audit;
using BlotterSync.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlotterSync.PublicAnalytics;

[ApiController]
[Authorize(Roles = "Admin")]
public sealed class IncidentWarehouseController : ControllerBase
{
    [HttpPost("api/staff/incident-warehouse/{periodId}/load")]
    [AuditOperation("Update", "IncidentWarehouse")]
    public async Task<IActionResult> Load(string periodId, [FromServices] BlotterSyncContext db, CancellationToken ct)
    {
        var policy = HttpContext.RequestServices.GetRequiredService<PublicAnalyticsPolicy>();
        if (!policy.Enabled || policy.Demo) return Conflict("An approved reporting policy is required.");
        var period = policy.Periods.SingleOrDefault(period => period.Id == periodId);
        if (period == null) return NotFound();
        if (period.EndsAt > DateTimeOffset.UtcNow) return Conflict("The reporting period is still open.");

        var warehouse = HttpContext.RequestServices.GetRequiredService<IncidentWarehouse>();
        if (!await warehouse.LoadAsync(db, policy, period, ct))
            return Conflict("The batch conflicts with existing warehouse dimensions.");
        return Ok(new { periodId, status = "Loaded" });
    }
}
