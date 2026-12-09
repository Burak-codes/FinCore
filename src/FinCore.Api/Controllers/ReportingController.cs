using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FinCore.Application;

namespace FinCore.Api.Controllers;

[ApiController, Route("api/v1"), Authorize(Roles = "Admin,Customer")]
public sealed class ReportingController(IReporting reporting, TimeProvider clock) : ControllerBase
{
    private Guid Requester => Guid.Parse(User.FindFirstValue("sub")!);
    private bool Admin => User.IsInRole("Admin");
    private ReportRange Range(string? startDate, string? endDate)
    {
        ValidateQuery("startDate", "endDate");
        return ReportRange.Parse(startDate, endDate, clock.GetUtcNow());
    }
    private void ValidateQuery(params string[] allowed)
    {
        foreach (var parameter in Request.Query)
            if (!allowed.Contains(parameter.Key, StringComparer.OrdinalIgnoreCase) || parameter.Value.Count != 1 || string.IsNullOrWhiteSpace(parameter.Value[0]))
                throw new ApplicationFailure(400, "invalid_request");
    }

    [HttpGet("accounts/{accountId:guid}/transactions")]
    public Task<HistoryPage> History(Guid accountId, string? start = null, string? end = null, string? type = null,
        string? minAmount = null, string? maxAmount = null, string sort = "completedAt", string direction = "desc", int page = 1, int pageSize = 20,
        CancellationToken token = default)
    {
        ValidateQuery("start", "end", "type", "minAmount", "maxAmount", "sort", "direction", "page", "pageSize");
        return reporting.History(accountId, Requester, Admin, HistoryFilter.Parse(start, end, type, minAmount, maxAmount, sort, direction, page, pageSize), token);
    }

    [HttpGet("transactions/{transactionId:guid}")]
    public Task<HistoryItem> Detail(Guid transactionId, CancellationToken token) => reporting.Detail(transactionId, Requester, Admin, token);

    [Authorize(Roles = "Admin"), HttpGet("reports/summary")]
    public Task<SummaryReport> Summary(string? startDate = null, string? endDate = null, CancellationToken token = default)
        => reporting.Summary(null, Requester, true, Range(startDate, endDate), token);

    [HttpGet("accounts/{accountId:guid}/reports")]
    public Task<SummaryReport> AccountReport(Guid accountId, string? startDate = null, string? endDate = null, CancellationToken token = default)
        => reporting.Summary(accountId, Requester, Admin, Range(startDate, endDate), token);

    [Authorize(Roles = "Admin"), HttpGet("reports/transaction-statistics")]
    public Task<SummaryReport> Statistics(string? startDate = null, string? endDate = null, CancellationToken token = default)
        => reporting.Summary(null, Requester, true, Range(startDate, endDate), token);

    [Authorize(Roles = "Admin"), HttpGet("reports/daily")]
    public Task<GroupedReport> Daily(string? startDate = null, string? endDate = null, CancellationToken token = default)
        => reporting.Grouped("daily", Requester, Range(startDate, endDate), token);

    [Authorize(Roles = "Admin"), HttpGet("reports/weekly")]
    public Task<GroupedReport> Weekly(string? startDate = null, string? endDate = null, CancellationToken token = default)
        => reporting.Grouped("weekly", Requester, Range(startDate, endDate), token);

    [Authorize(Roles = "Admin"), HttpGet("reports/monthly")]
    public Task<GroupedReport> Monthly(string? startDate = null, string? endDate = null, CancellationToken token = default)
        => reporting.Grouped("monthly", Requester, Range(startDate, endDate), token);

    [Authorize(Roles = "Admin"), HttpGet("reports/reconciliation")]
    public Task<ReconciliationReport> Reconciliation(Guid? accountId = null, int page = 1, int pageSize = 20, CancellationToken token = default)
    {
        ValidateQuery("accountId", "page", "pageSize");
        return reporting.Reconcile(accountId, Requester, new(page, pageSize), token);
    }
}
