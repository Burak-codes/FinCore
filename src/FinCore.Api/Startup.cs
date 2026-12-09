using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using FinCore.Application;
using FinCore.Infrastructure.Database;
using FinCore.Infrastructure.Identity;
using FinCore.Domain;
using Npgsql;
namespace FinCore.Api;
public static class Startup
{
    public static LocalConfiguration? Configure(WebApplicationBuilder builder)
    {
        builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Extensions.TryAdd("code", context.ProblemDetails.Status switch
            {
                400 => "invalid_request", 401 => "authentication_required", 403 => "authorization_denied",
                404 => "resource_not_found", 409 => context.ProblemDetails.Title ?? "business_conflict", 429 => "rate_limit_exceeded", _ => "request_failed"
            });
            context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.Items["CorrelationId"];
            if (context.HttpContext.Items["CorrelationId"] is string correlation)
                context.HttpContext.Response.Headers["X-Correlation-ID"] = correlation;
        }); builder.Services.AddHealthChecks();
        builder.Logging.AddJsonConsole();
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogLevel.None);
        var environment = builder.Configuration["Yui:Environment"];
        if (environment is null) return null;
        var root = new DirectoryInfo(builder.Configuration["Yui:Root"] ?? Directory.GetCurrentDirectory());
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FinCore.slnx"))) root = root.Parent;
        if (root is null) throw new InvalidOperationException("FinCore project root missing.");
        var local = LocalConfiguration.Load(root.FullName, environment);
        var poolMaximum = builder.Configuration.GetValue("Yui:PoolMaximum", 100);
        if (poolMaximum is < 1 or > 100) throw new InvalidOperationException("Invalid database pool maximum.");
        local = local with { RuntimeConnection = new NpgsqlConnectionStringBuilder(local.RuntimeConnection)
            { MaxPoolSize = poolMaximum, ApplicationName = "YuiApi" }.ConnectionString };
        builder.Services.AddManagement(local);
        builder.Services.AddSingleton(TimeProvider.System);
        var financialSettings = new FinancialSettings(
            builder.Configuration.GetValue("Finance:LockTimeoutSeconds", 5),
            builder.Configuration.GetValue("Finance:CommandTimeoutSeconds", 15),
            builder.Configuration.GetValue("Finance:RequestsPerMinute", 60));
        financialSettings.Validate();
        builder.Services.AddSingleton(financialSettings);
        builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false; o.IncludeErrorDetails = false;
            o.TokenValidationParameters = new()
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(local.SigningKey),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256], RequireSignedTokens = true,
                ValidateIssuer = true, ValidIssuer = LocalConfiguration.Issuer,
                ValidateAudience = true, ValidAudience = LocalConfiguration.Audience,
                ValidateLifetime = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "sub", RoleClaimType = "role"
            };
            o.Events = new JwtBearerEvents { OnTokenValidated = async context =>
            {
                if (!Guid.TryParse(context.Principal?.FindFirstValue("sub"), out var id)) { context.Fail("Invalid identity."); return; }
                var db = context.HttpContext.RequestServices.GetRequiredService<FinCoreDbContext>();
                var user = await db.Users.AsNoTracking().Where(x => x.Id == id).Select(x => new
                {
                    x.LockoutEnd,
                    Roles = (from membership in db.UserRoles join role in db.Roles on membership.RoleId equals role.Id
                             where membership.UserId == x.Id select role.Name!).ToArray()
                }).SingleOrDefaultAsync();
                if (user is null || (user.LockoutEnd is not null && user.LockoutEnd > DateTimeOffset.UtcNow)) context.Fail("Invalid identity.");
                else
                {
                    var claimed = context.Principal!.FindAll("role").Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
                    if (!claimed.SetEquals(user.Roles))
                        foreach (var identity in context.Principal.Identities)
                            foreach (var role in identity.FindAll("role").ToArray()) identity.RemoveClaim(role);
                    // A valid identity with stale/mismatched roles has no authorizing role:
                    // protected endpoints return403. Never promote to newly assigned DB roles.
                }
            }};
        });
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy("CustomerOnly", p => p.RequireAuthenticatedUser().RequireRole("Customer").RequireAssertion(c => !c.User.IsInRole("Admin")));
            o.AddPolicy("FinancialInitiator", p => p.RequireAssertion(c => FinancialAuthorization.CanInitiate(c.User)));
        });
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.OnRejected = async (context, token) => await Results.Problem(statusCode: 429, title: "rate_limit_exceeded",
                extensions: new Dictionary<string, object?> { ["code"] = "rate_limit_exceeded" }).ExecuteAsync(context.HttpContext);
            o.AddPolicy("finance", context => RateLimitPartition.GetFixedWindowLimiter(context.User.FindFirstValue("sub") ?? "anonymous", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = financialSettings.RequestsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
            o.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
        });
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(o =>
        {
            o.SwaggerDoc("v1", new OpenApiInfo { Title = "FinCore — Financial Transaction System", Version = "v1" });
            o.OperationFilter<AnonymousOperationFilter>();
            o.OperationFilter<EndpointContractOperationFilter>();
            o.SchemaFilter<FinancialAmountSchemaFilter>();
            o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" });
            o.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] });
        });
        return local;
    }
    public static void Pipeline(WebApplication app, bool configured)
    {
        app.UseExceptionHandler(handler => handler.Run(async context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var failure = error as ApplicationFailure;
            var code = failure?.Code ?? (error as FinancialValidationException)?.Code ?? "internal_error";
            await Results.Problem(statusCode: failure?.Status ?? (error is FinancialValidationException ? 400 : 500), title: code,
                extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(context);
        }));
        app.UseStatusCodePages();
        app.Use(async (context, next) =>
        {
            var correlation = Guid.TryParse(context.Request.Headers["X-Correlation-ID"], out var parsed) ? parsed : Guid.NewGuid();
            context.Items["CorrelationId"] = correlation.ToString();
            context.Response.Headers["X-Correlation-ID"] = correlation.ToString();
            await next(context);
            app.Logger.LogInformation("Request completed {CorrelationId} {StatusCode}", correlation, context.Response.StatusCode);
        });
        app.MapHealthChecks("/api/v1/health/live");
        if (!configured) return;
        app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
        app.MapControllers().RequireAuthorization();
        app.MapGet("/api/v1/health/ready", async (DatabaseReadiness readiness, CancellationToken token) =>
        {
            return await readiness.Check(token) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503);
        }).AllowAnonymous();
        if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
    }
}
