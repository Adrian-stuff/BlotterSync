using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace BlotterSync.Audit;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class AuditOperationAttribute(string action, string resource, string? routeId = null) : Attribute, IFilterMetadata
{
    public string Action { get; } = action;
    public string Resource { get; } = resource;
    public string? RouteId { get; } = routeId;
    public string? ResultId { get; init; }
}

internal sealed class AdministrativeAuditFilter(AdministrativeAuditStore store) : IAsyncActionFilter, IOrderedFilter
{
    // Run before the automatic model validation filter, after authorization.
    public int Order => -2100;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var operation = context.Filters.OfType<AuditOperationAttribute>().SingleOrDefault();
        var user = context.HttpContext.User;
        if (operation == null || user.Identity?.IsAuthenticated != true ||
            !int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var officerId))
        {
            await next();
            return;
        }

        var operationId = Guid.NewGuid();
        var targetId = operation.RouteId != null
            ? Identifier(context.RouteData.Values[operation.RouteId]) ?? "unknown"
            : "collection";

        Task AppendAsync(string outcome, int? statusCode, string id) => store.AppendAsync(new AdministrativeAuditEvent
        {
            ActorOfficerId = officerId,
            OperationId = operationId,
            Action = operation.Action,
            Resource = operation.Resource,
            TargetId = id,
            Outcome = outcome,
            StatusCode = statusCode
        });

        await AppendAsync("Started", null, targetId);
        ActionExecutedContext executed;
        try
        {
            executed = await next();
        }
        catch
        {
            await AppendAsync("Failed", 500, targetId);
            throw;
        }

        var status = executed.Exception is not null && !executed.ExceptionHandled ? 500 : executed.Result switch
        {
            ForbidResult => 403,
            ChallengeResult => 401,
            IStatusCodeActionResult { StatusCode: int code } => code,
            _ => executed.HttpContext.Response.StatusCode
        };

        if (status is >= 200 and < 300 && operation.ResultId is { } key &&
            executed.Result is ObjectResult { Value: { } value })
        {
            // The attribute names one allowed identifier. Never serialize or inspect other result values.
            targetId = Identifier(value.GetType().GetProperty(key)?.GetValue(value)) ?? targetId;
        }

        var outcome = status >= 500 ? "Failed" : status >= 400 ? "Rejected" : "Succeeded";
        await AppendAsync(outcome, status, targetId);
    }

    private static string? Identifier(object? value) => value switch
    {
        int number => number.ToString(CultureInfo.InvariantCulture),
        Guid uuid => uuid.ToString("D"),
        string text when Guid.TryParse(text, out var uuid) => uuid.ToString("D"),
        string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) =>
            number.ToString(CultureInfo.InvariantCulture),
        string text when text.Length == 7 && DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) =>
            month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => null
    };
}
