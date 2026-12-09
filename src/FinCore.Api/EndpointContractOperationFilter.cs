using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using FinCore.Api.Controllers;
using FinCore.Application;

namespace FinCore.Api;

public sealed class EndpointContractOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var financial = context.MethodInfo.DeclaringType == typeof(FinancialController);
        var creation = context.MethodInfo.DeclaringType == typeof(ManagementController)
            && context.MethodInfo.Name is nameof(ManagementController.CreateCustomer)
                or nameof(ManagementController.AdminAccount) or nameof(ManagementController.OwnAccount);
        if (!financial && !creation) return;

        if (financial)
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Idempotency-Key", In = ParameterLocation.Header, Required = true,
                Description = "Same key and payload replay the stored result; use a new key for a new operation.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = 128, Pattern = "^[A-Za-z0-9._:-]+$" }
            });
        }
        operation.Responses ??= [];
        operation.Responses.Remove("200");
        var successType = financial ? typeof(FinancialResult)
            : context.MethodInfo.Name == nameof(ManagementController.CreateCustomer) ? typeof(CustomerView) : typeof(AccountView);
        operation.Responses[financial ? "200" : "201"] = Response(financial ? "Terminal financial result (including authorized replay)" : "Created", successType, "application/json");
        var errors = financial ? new[] { 400, 401, 403, 404, 409, 429, 500, 503 }
            : context.MethodInfo.Name == nameof(ManagementController.CreateCustomer) ? new[] { 400, 401, 403, 500 }
            : new[] { 400, 401, 403, 404, 500 };
        foreach (var code in errors)
            operation.Responses[code.ToString(System.Globalization.CultureInfo.InvariantCulture)] = Response(code switch
            {
                400 => "Invalid request, amount or idempotency key",
                401 => "Authentication required or invalid token",
                403 => "Role or financial initiation denied",
                404 => "Resource absent or inaccessible",
                409 => financial ? "Business rejection or idempotency payload conflict" : "Creation conflict",
                429 => "Requester rate limit exceeded",
                503 => "Temporary database failure or uncertain commit outcome; retry with the same key",
                _ => "Sanitized internal error"
            }, typeof(ProblemDetails), "application/problem+json");

        OpenApiResponse Response(string description, Type type, string mediaType) => new()
        {
            Description = description,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                [mediaType] = new() { Schema = context.SchemaGenerator.GenerateSchema(type, context.SchemaRepository) }
            }
        };
    }
}
