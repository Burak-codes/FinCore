using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using FinCore.Application;
using FinCore.Domain;

namespace FinCore.Api.Controllers;

public sealed record AccountOperationRequest(Guid AccountId, JsonElement Amount, [Required] string Currency);
public sealed record TransferRequest(Guid SourceAccountId, Guid TargetAccountId, JsonElement Amount, [Required] string Currency);

[ApiController, Route("api/v1/transactions"), Authorize(Policy = "FinancialInitiator"), EnableRateLimiting("finance")]
public sealed class FinancialController(IFinance finance) : ControllerBase
{
    [HttpPost("deposit")]
    public Task<IActionResult> Deposit(AccountOperationRequest dto, CancellationToken token)
        => Execute(FinancialType.Deposit, null, dto.AccountId, dto.Amount, dto.Currency, token);

    [HttpPost("withdraw")]
    public Task<IActionResult> Withdraw(AccountOperationRequest dto, CancellationToken token)
        => Execute(FinancialType.Withdrawal, dto.AccountId, null, dto.Amount, dto.Currency, token);

    [HttpPost("transfer")]
    public Task<IActionResult> Transfer(TransferRequest dto, CancellationToken token)
        => Execute(FinancialType.Transfer, dto.SourceAccountId, dto.TargetAccountId, dto.Amount, dto.Currency, token);

    private async Task<IActionResult> Execute(FinancialType type, Guid? source, Guid? target, JsonElement amount, string currency, CancellationToken token)
    {
        var keys = Request.Headers["Idempotency-Key"];
        var key = keys.Count == 1 ? keys[0] : null;
        if (key is null || key.Length is < 1 or > 128 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or ':' or '-')))
            throw new ApplicationFailure(400, "invalid_idempotency_key");
        if (amount.ValueKind != JsonValueKind.Number) throw new ApplicationFailure(400, "invalid_amount");
        var request = new FinancialRequest(type, source, target, Money.ParseExact(amount.GetRawText()), currency);
        var result = await finance.Execute(Guid.Parse(User.FindFirstValue("sub")!), key, request, token);
        if (result.HttpStatus == 200) return Ok(result);
        return Problem(statusCode: result.HttpStatus, title: result.FailureCode,
            extensions: new Dictionary<string, object?> { ["transactionId"] = result.Id, ["transactionNumber"] = result.TransactionNumber });
    }
}
