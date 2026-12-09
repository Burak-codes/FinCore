using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using FinCore.Application;
using FinCore.Domain;
using FinCore.Infrastructure.Database;
using FinCore.Infrastructure.Identity;
namespace FinCore.IntegrationTests;

[Trait("Category", "Management")]
public sealed class ManagementApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccountsRequireCustomerOrAdminRole_NotOnlyValidSubject(bool guestRole)
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var person = await Customer(admin); using var own = await Login(factory, person.Username, person.Password);
        var account = await OwnAccount(own);
        using var scope = factory.Services.CreateScope();
        var userId = await scope.ServiceProvider.GetRequiredService<FinCoreDbContext>().Users.Where(x => x.UserName == person.Username).Select(x => x.Id).SingleAsync();
        var claims = new List<Claim> { new("sub", userId.ToString()) };
        if (guestRole) claims.Add(new("role", "Guest"));
        var token = new JwtSecurityToken(LocalConfiguration.Issuer, LocalConfiguration.Audience, claims,
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(new SymmetricSecurityKey(Convert.FromHexString(Secret("test-jwt-key"))), SecurityAlgorithms.HmacSha256));
        own.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        foreach (var route in new[] { "/api/v1/accounts", $"/api/v1/accounts/{account.Id}", $"/api/v1/accounts/{account.Id}/balance" })
            Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync(route)).StatusCode);
    }

    [Fact]
    public async Task SqlInjectionLoginInputAndInternalErrorDoNotExposeData()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        using var anonymous = factory.CreateClient();
        var injection = await anonymous.PostAsJsonAsync("/api/v1/auth/login", new { username = "' OR 1=1 --", password = "synthetic-invalid" });
        Assert.Equal(HttpStatusCode.Unauthorized, injection.StatusCode);
        var error = await admin.PostAsJsonAsync("/api/v1/customers", new { username = "error-" + Guid.NewGuid().ToString("N"), password = "Aa1!" + Guid.NewGuid().ToString("N"), firstName = "ForceInternalError", lastName = "Synthetic" });
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        var body = await error.Content.ReadAsStringAsync();
        var sensitive = new[] { "provider failure", "Exception", "SELECT ", "Password=", "StackTrace" }.Any(value => body.Contains(value, StringComparison.OrdinalIgnoreCase));
        Assert.False(sensitive, "Internal diagnostic appeared in public response.");
        using var scope = factory.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<FinCoreDbContext>().Customers.AnyAsync(x => x.FirstName == "ForceInternalError"));
    }

    private static string Secret(string name) => File.ReadAllText(Path.Combine(FeatureFactory.Root, ".local", "secrets", name)).Trim();
    private static async Task<HttpClient> Admin(FeatureFactory factory)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = Secret("test-admin-login"), password = Secret("test-admin-password") });
        if (response.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("Admin login failed; credentials suppressed.");
        var login = await response.Content.ReadFromJsonAsync<LoginResult>() ?? throw new InvalidOperationException("Login result missing.");
        client.DefaultRequestHeaders.Authorization = new("Bearer", login.AccessToken); return client;
    }
    private static async Task<(CustomerView View, string Username, string Password)> Customer(HttpClient admin, string first = "Synthetic")
    {
        var username = "user-" + Guid.NewGuid().ToString("N"); var password = "Aa1!" + Guid.NewGuid().ToString("N");
        var response = await admin.PostAsJsonAsync("/api/v1/customers", new { username, password, firstName = first, lastName = "Test" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await response.Content.ReadFromJsonAsync<CustomerView>())!, username, password);
    }
    private static async Task<HttpClient> Login(FeatureFactory factory, string username, string password)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<LoginResult>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", data.AccessToken); return client;
    }
    private static async Task<AccountView> OwnAccount(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/accounts", new { });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountView>())!;
    }
    [Fact]
    public async Task ValidLogin_AndGenericInvalidCredentials_NoCredentialLogging()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(admin.DefaultRequestHeaders.Authorization!.Parameter);
        Assert.InRange((token.ValidTo - token.ValidFrom).TotalMinutes, 59.9, 60.1);
        using var anonymous = factory.CreateClient();
        var known = await anonymous.PostAsJsonAsync("/api/v1/auth/login", new { username = Secret("test-admin-login"), password = "invalid-attempt" });
        var unknown = await anonymous.PostAsJsonAsync("/api/v1/auth/login", new { username = "missing-" + Guid.NewGuid().ToString("N"), password = "invalid-attempt" });
        Assert.Equal(HttpStatusCode.Unauthorized, known.StatusCode); Assert.Equal(known.StatusCode, unknown.StatusCode);
        var a = await known.Content.ReadFromJsonAsync<JsonElement>(); var b = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(a.GetProperty("title").GetString(), b.GetProperty("title").GetString());
        // Reset the shared synthetic admin's failed count through actual successful login.
        using var reset = await Admin(factory);
        var log = string.Join("\n", factory.Logs.Entries);
        // Boolean assertion deliberately avoids including an actual secret in failure diagnostics.
        var leaked = new[] { Secret("test-admin-password"), Secret("test-jwt-key"), admin.DefaultRequestHeaders.Authorization.Parameter! }.Any(value => log.Contains(value, StringComparison.Ordinal));
        Assert.False(leaked, "Sensitive authentication data appeared in captured logs; values suppressed.");
    }
    [Fact]
    public async Task MissingJwtDenied()
    {
        using var factory = new FeatureFactory(); using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/v1/accounts");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
    [Theory]
    [InlineData("expired")][InlineData("signature")][InlineData("issuer")][InlineData("audience")]
    [InlineData("unsigned")][InlineData("algorithm")][InlineData("subject")]
    public async Task InvalidTokensDenied(string mode)
    {
        using var factory = new FeatureFactory(); using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
        var username = Secret("test-admin-login");
        var id = await db.Users.Where(x => x.UserName == username).Select(x => x.Id).SingleAsync();
        var key = Convert.FromHexString(Secret("test-jwt-key"));
        if (mode == "signature") key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        var credentials = mode == "unsigned" ? null : new SigningCredentials(new SymmetricSecurityKey(key), mode == "algorithm" ? SecurityAlgorithms.HmacSha384 : SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(mode == "issuer" ? "wrong" : LocalConfiguration.Issuer,
            mode == "audience" ? "wrong" : LocalConfiguration.Audience,
            [new Claim("sub", (mode == "subject" ? Guid.NewGuid() : id).ToString()), new Claim("role", "Admin")],
            DateTime.UtcNow.AddHours(-2), mode == "expired" ? DateTime.UtcNow.AddHours(-1) : DateTime.UtcNow.AddHours(1), credentials);
        client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/customers")).StatusCode);
    }
    [Fact]
    public async Task CustomerLifecycle_UsesIdentityHash_AndEnforcesRoles()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var person = await Customer(admin);
        var updated = await admin.PutAsJsonAsync($"/api/v1/customers/{person.View.Id}", new { firstName = "Changed", lastName = "Synthetic" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var page = (await admin.GetFromJsonAsync<Page<CustomerView>>("/api/v1/customers?pageSize=100"))!;
        Assert.Contains(page.Items, x => x.Id == person.View.Id);
        using var own = await Login(factory, person.Username, person.Password);
        var me = (await own.GetFromJsonAsync<CustomerView>("/api/v1/customers/me"))!;
        Assert.Equal(person.View.Id, me.Id); Assert.Equal("Changed", me.FirstName);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync("/api/v1/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PostAsJsonAsync("/api/v1/customers", new { })).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
        var user = await db.Users.SingleAsync(x => x.UserName == person.Username);
        Assert.NotNull(user.PasswordHash); Assert.False(user.PasswordHash == person.Password);
        Assert.Equal(PasswordVerificationResult.Success, scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().PasswordHasher.VerifyHashedPassword(user, user.PasswordHash!, person.Password));
        var roles = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetRolesAsync(user);
        Assert.Single(roles); Assert.Equal("Customer", roles[0]);
    }
    [Fact]
    public async Task AccountLifecycle_ZeroTryUnique_OwnershipFiltering_AndStatusAuthorization()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var a = await Customer(admin); var b = await Customer(admin);
        using var own = await Login(factory, a.Username, a.Password);
        var one = await OwnAccount(own); var two = await OwnAccount(own);
        Assert.Equal(0m, one.Balance); Assert.Equal("TRY", one.Currency); Assert.True(one.IsActive);
        Assert.Equal(a.View.Id, one.CustomerId); Assert.NotEqual(one.AccountNumber, two.AccountNumber);
        var foreignResponse = await admin.PostAsJsonAsync($"/api/v1/customers/{b.View.Id}/accounts", new { });
        Assert.Equal(HttpStatusCode.Created, foreignResponse.StatusCode);
        var foreign = (await foreignResponse.Content.ReadFromJsonAsync<AccountView>())!;
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/accounts/{foreign.Id}")).StatusCode);
        var adminList = (await admin.GetFromJsonAsync<Page<AccountView>>("/api/v1/accounts?pageSize=100"))!;
        Assert.Contains(adminList.Items, x => x.Id == foreign.Id);
        Assert.Contains(adminList.Items, x => x.Id == one.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/v1/accounts/{foreign.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/v1/accounts/{foreign.Id}/balance")).StatusCode);
        var list = (await own.GetFromJsonAsync<Page<AccountView>>("/api/v1/accounts"))!;
        Assert.Equal(2, list.Total); Assert.All(list.Items, x => Assert.Equal(a.View.Id, x.CustomerId));
        Assert.Equal(20, list.PageSize);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PatchAsJsonAsync($"/api/v1/accounts/{one.Id}/status", new { isActive = false })).StatusCode);
        var status = await admin.PatchAsJsonAsync($"/api/v1/accounts/{one.Id}/status", new { isActive = false });
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var detail = (await own.GetFromJsonAsync<AccountView>($"/api/v1/accounts/{one.Id}"))!;
        Assert.False(detail.IsActive); Assert.Equal(0m, detail.Balance);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync($"/api/v1/accounts/{one.Id}/balance")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await own.PostAsJsonAsync("/api/v1/accounts", new { balance = 100, customerId = b.View.Id, role = "Admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/v1/accounts/{one.Id}/status", new { isActive = true, balance = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await own.GetAsync("/api/v1/accounts?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/v1/accounts/%27%20OR%201=1--")).StatusCode);
    }
    [Fact]
    public async Task CustomerIdentityCreationRollsBackAfterInjectedCustomerSaveFailure()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var username = "rollback-" + Guid.NewGuid().ToString("N");
        var response = await admin.PostAsJsonAsync("/api/v1/customers", new { username, password = "Aa1!" + Guid.NewGuid().ToString("N"), firstName = "ForceRollback", lastName = "Synthetic" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FinCoreDbContext>();
        Assert.False(await db.Users.AnyAsync(x => x.UserName == username));
        Assert.False(await db.Customers.AnyAsync(x => x.FirstName == "ForceRollback"));
    }
    [Theory]
    [InlineData("name")][InlineData("password")][InlineData("role")][InlineData("owner")]
    public async Task InvalidDtoAndProtectedFieldsRejected(string mode)
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var payload = new Dictionary<string, object> { ["username"] = "invalid-" + Guid.NewGuid().ToString("N"), ["password"] = "Aa1!" + Guid.NewGuid().ToString("N"), ["firstName"] = "Synthetic", ["lastName"] = "Test" };
        if (mode == "name") payload["firstName"] = "   ";
        if (mode == "password") payload["password"] = "short";
        if (mode == "role") payload["role"] = "Admin";
        if (mode == "owner") payload["userId"] = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/customers", payload)).StatusCode);
    }
    [Fact]
    public async Task DatabaseConstraintsAndColumnPrivilegesAreEnforced()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var person = await Customer(admin); using var own = await Login(factory, person.Username, person.Password);
        var account = await OwnAccount(own);
        await using var connection = await TestDatabase.OpenVerifiedAsync();
        foreach (var mode in new[] { "balance", "currency", "owner", "unique" })
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand("INSERT INTO yui.\"Accounts\" (\"Id\",\"CustomerId\",\"AccountNumber\",\"Balance\",\"Currency\",\"IsActive\",\"CreatedAt\") VALUES (@id,@customer,@number,@balance,@currency,true,now())", connection, transaction);
            command.Parameters.AddWithValue("id", Guid.NewGuid()); command.Parameters.AddWithValue("customer", mode == "owner" ? Guid.NewGuid() : person.View.Id);
            command.Parameters.AddWithValue("number", mode == "unique" ? account.AccountNumber : "YUI" + Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("balance", mode == "balance" ? -1m : 0m); command.Parameters.AddWithValue("currency", mode == "currency" ? "USD" : "TRY");
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(mode == "unique" ? "23505" : mode == "owner" ? "23503" : "23514", error.SqlState);
            await transaction.RollbackAsync();
        }
        foreach (var column in new[] { "Balance", "CustomerId" })
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand($"UPDATE yui.\"Accounts\" SET \"{column}\"=\"{column}\" WHERE \"Id\"=@id", connection, transaction);
            command.Parameters.AddWithValue("id", account.Id);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync())).SqlState);
            await transaction.RollbackAsync();
        }
        await using var privilege = new NpgsqlCommand("SELECT NOT has_schema_privilege(current_user,'yui','CREATE') AND has_schema_privilege('yui_test_migration','yui','CREATE') AND NOT pg_has_role(current_user,'yui_test_migration','MEMBER')", connection);
        Assert.Equal(true, await privilege.ExecuteScalarAsync());
        await using var fk = new NpgsqlCommand("SELECT count(*) FROM pg_constraint WHERE connamespace='yui'::regnamespace AND conname IN ('FK_Accounts_Customers_CustomerId','FK_Customers_AspNetUsers_UserId') AND confdeltype='r'", connection);
        Assert.Equal(2L, await fk.ExecuteScalarAsync());
    }
    [Fact]
    public async Task ReadinessOpenApiCorrelationAndFutureFinancialPolicy()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var ready = await admin.GetAsync("/api/v1/health/ready"); Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.True(Guid.TryParse(ready.Headers.GetValues("X-Correlation-ID").Single(), out _));
        var document = await admin.GetAsync("/swagger/v1/swagger.json"); Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        var json = await document.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));
        using var scope = factory.Services.CreateScope(); var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        foreach (var roles in new[] { new[] { "Admin" }, new[] { "Admin", "Customer" } })
        {
            var identity = new ClaimsIdentity(roles.Select(x => new Claim(ClaimTypes.Role, x)), "test-policy");
            Assert.False((await authorization.AuthorizeAsync(new ClaimsPrincipal(identity), null, "FinancialInitiator")).Succeeded);
        }
    }
    [Fact]
    public async Task LoginRateLimitIsActuallyEnforced()
    {
        using var factory = new FeatureFactory(); using var client = factory.CreateClient();
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "missing-rate", password = "not-a-real-credential" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "missing-rate", password = "not-a-real-credential" })).StatusCode);
    }
    [Fact]
    public async Task IdentityLockoutAppliesToSyntheticCustomer()
    {
        using var factory = new FeatureFactory(); using var admin = await Admin(factory);
        var person = await Customer(admin); using var client = factory.CreateClient();
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { username = person.Username, password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { username = person.Username, password = person.Password })).StatusCode);
    }
}
