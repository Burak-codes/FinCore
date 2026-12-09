using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using FinCore.Application;
namespace FinCore.Api.Controllers;
public sealed record LoginRequest([Required, StringLength(64)] string Username, [Required, StringLength(128)] string Password);
public sealed record CreateCustomerRequest([Required, StringLength(64), RegularExpression("^[A-Za-z0-9._-]+$")] string Username,
    [Required, StringLength(128, MinimumLength = 12)] string Password,
    [Required, StringLength(100)] string FirstName, [Required, StringLength(100)] string LastName);
public sealed record UpdateCustomerRequest([Required, StringLength(100)] string FirstName, [Required, StringLength(100)] string LastName);
public sealed record StatusRequest([Required] bool? IsActive);
public sealed record EmptyRequest;
[ApiController, Route("api/v1"), Authorize(Roles = "Admin,Customer")]
public sealed class ManagementController(IManagement service) : ControllerBase
{
    private Guid Requester => Guid.Parse(User.FindFirstValue("sub")!);
    private bool Admin => User.IsInRole("Admin");
    [AllowAnonymous, HttpPost("auth/login"), EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginRequest dto)
    {
        var result = await service.Login(dto.Username, dto.Password);
        return result is null ? Problem(statusCode: 401, title: "Authentication failed.") : Ok(result);
    }
    [Authorize(Roles = "Admin"), HttpPost("customers")]
    public async Task<IActionResult> CreateCustomer(CreateCustomerRequest dto)
    {
        var result = await service.CreateCustomer(dto.Username, dto.Password, dto.FirstName, dto.LastName);
        return Created($"/api/v1/customers/{result.Id}", result);
    }
    [Authorize(Roles = "Admin"), HttpPut("customers/{id:guid}")]
    public async Task<CustomerView> Update(Guid id, UpdateCustomerRequest dto) => await service.UpdateCustomer(id, dto.FirstName, dto.LastName);
    [Authorize(Roles = "Admin"), HttpGet("customers")]
    public async Task<Page<CustomerView>> Customers([Range(1, 1000000)] int page = 1, [Range(1, 100)] int pageSize = 20) => await service.Customers(page, pageSize);
    [Authorize(Policy = "CustomerOnly"), HttpGet("customers/me")]
    public async Task<CustomerView> Me() => await service.Me(Requester);
    [Authorize(Roles = "Admin"), HttpPost("customers/{id:guid}/accounts")]
    public async Task<IActionResult> AdminAccount(Guid id, EmptyRequest dto)
    {
        var result = await service.CreateAccount(id, Requester, true);
        return Created($"/api/v1/accounts/{result.Id}", result);
    }
    [Authorize(Policy = "CustomerOnly"), HttpPost("accounts")]
    public async Task<IActionResult> OwnAccount(EmptyRequest dto)
    {
        var result = await service.CreateAccount(null, Requester, false);
        return Created($"/api/v1/accounts/{result.Id}", result);
    }
    [HttpGet("accounts")]
    public async Task<Page<AccountView>> Accounts([Range(1, 1000000)] int page = 1, [Range(1, 100)] int pageSize = 20) => await service.Accounts(Requester, Admin, page, pageSize);
    [HttpGet("accounts/{id:guid}")]
    public async Task<AccountView> Account(Guid id) => await service.Account(id, Requester, Admin);
    [HttpGet("accounts/{id:guid}/balance")]
    public async Task<IActionResult> Balance(Guid id)
    {
        var account = await service.Account(id, Requester, Admin);
        return Ok(new { account.Id, account.Balance, account.Currency });
    }
    [Authorize(Roles = "Admin"), HttpPatch("accounts/{id:guid}/status")]
    public async Task<AccountView> Status(Guid id, StatusRequest dto) => await service.SetStatus(id, dto.IsActive!.Value);
}
