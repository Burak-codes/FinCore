using FinCore.Domain;

namespace FinCore.Application;

public sealed record CustomerView(Guid Id, string FirstName, string LastName, DateTime CreatedAt);
public sealed record AccountView(Guid Id, Guid CustomerId, string AccountNumber, decimal Balance, string Currency, bool IsActive);
public sealed record Page<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, int Total);
public sealed record LoginResult(string AccessToken, DateTime ExpiresAt);
public sealed class ApplicationFailure(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}
public interface IManagement
{
    Task<LoginResult?> Login(string username, string password);
    Task<CustomerView> CreateCustomer(string username, string password, string firstName, string lastName);
    Task<CustomerView> UpdateCustomer(Guid id, string firstName, string lastName);
    Task<Page<CustomerView>> Customers(int page, int size);
    Task<CustomerView> Me(Guid userId);
    Task<AccountView> CreateAccount(Guid? customerId, Guid requesterId, bool admin);
    Task<Page<AccountView>> Accounts(Guid requesterId, bool admin, int page, int size);
    Task<AccountView> Account(Guid id, Guid requesterId, bool admin);
    Task<AccountView> SetStatus(Guid id, bool active);
}
