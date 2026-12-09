using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;

namespace FinCore.Infrastructure.Identity;

public sealed class Management(FinCoreDbContext db, UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn, LocalConfiguration config, FinancialSettings financialSettings) : IManagement
{
    public async Task<LoginResult?> Login(string username, string password)
    {
        var user = await users.FindByNameAsync(username);
        if (user is null)
        {
            _ = users.PasswordHasher.HashPassword(new ApplicationUser(), password);
            return null;
        }
        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!result.Succeeded) return null;
        var roles = await users.GetRolesAsync(user);
        var now = DateTime.UtcNow; var expires = now.AddMinutes(60);
        var claims = new List<Claim> { new("sub", user.Id.ToString()), new("jti", Guid.NewGuid().ToString()) };
        claims.AddRange(roles.Select(x => new Claim("role", x)));
        var token = new JwtSecurityToken(LocalConfiguration.Issuer, LocalConfiguration.Audience, claims,
            now, expires, new SigningCredentials(new SymmetricSecurityKey(config.SigningKey), SecurityAlgorithms.HmacSha256));
        return new(new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
    public async Task<CustomerView> CreateCustomer(string username, string password, string firstName, string lastName)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = username, LockoutEnabled = true };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) throw new ApplicationFailure(400, "customer_creation_rejected");
        if (!(await users.AddToRoleAsync(user, "Customer")).Succeeded) throw new ApplicationFailure(400, "customer_creation_rejected");
        var customer = new Customer(user.Id, firstName, lastName);
        db.Customers.Add(customer);
        await db.SaveChangesAsync(); await transaction.CommitAsync();
        return View(customer);
    }
    public async Task<CustomerView> UpdateCustomer(Guid id, string firstName, string lastName)
    {
        var customer = await db.Customers.FindAsync(id) ?? throw Missing();
        customer.Rename(firstName, lastName); await db.SaveChangesAsync(); return View(customer);
    }
    public async Task<Page<CustomerView>> Customers(int page, int size)
    {
        var query = db.Customers.AsNoTracking(); var total = await query.CountAsync();
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page - 1) * size).Take(size)
            .Select(x => new CustomerView(x.Id, x.FirstName, x.LastName, x.CreatedAt)).ToListAsync();
        return new(rows, page, size, total);
    }
    public async Task<CustomerView> Me(Guid userId)
        => View(await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId) ?? throw Missing());
    public async Task<AccountView> CreateAccount(Guid? customerId, Guid requesterId, bool admin)
    {
        var owner = admin ? customerId ?? throw new ApplicationFailure(400, "customer_required")
            : (await Me(requesterId)).Id;
        if (!await db.Customers.AnyAsync(x => x.Id == owner)) throw Missing();
        var account = new Account(owner); db.Accounts.Add(account); await db.SaveChangesAsync(); return View(account);
    }
    private IQueryable<Account> Scoped(Guid user, bool admin)
        => admin ? db.Accounts : db.Accounts.Where(a => db.Customers.Any(c => c.Id == a.CustomerId && c.UserId == user));
    public async Task<Page<AccountView>> Accounts(Guid requesterId, bool admin, int page, int size)
    {
        var query = Scoped(requesterId, admin).AsNoTracking(); var total = await query.CountAsync();
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page - 1) * size).Take(size).ToListAsync();
        return new(rows.Select(View).ToList(), page, size, total);
    }
    public async Task<AccountView> Account(Guid id, Guid requesterId, bool admin)
        => View(await Scoped(requesterId, admin).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id) ?? throw Missing());
    public async Task<AccountView> SetStatus(Guid id, bool active)
    {
        db.Database.SetCommandTimeout(financialSettings.CommandTimeoutSeconds);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('lock_timeout', {financialSettings.LockTimeoutSeconds + "s"}, true), set_config('statement_timeout', {financialSettings.CommandTimeoutSeconds + "s"}, true)");
        // Single account row: the same UUID ordering protocol extends to future multi-account operations.
        var locked = await db.Accounts.FromSqlInterpolated($"SELECT * FROM yui.\"Accounts\" WHERE \"Id\" = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync() ?? throw Missing();
        db.Attach(locked);
        locked.ChangeStatus(active); await db.SaveChangesAsync(); await transaction.CommitAsync(); return View(locked);
    }
    private static ApplicationFailure Missing() => new(404, "resource_not_found");
    private static CustomerView View(Customer c) => new(c.Id, c.FirstName, c.LastName, c.CreatedAt);
    private static AccountView View(Account a) => new(a.Id, a.CustomerId, a.AccountNumber, a.Balance, a.Currency, a.IsActive);
}
