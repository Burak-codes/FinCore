using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using FinCore.Api.Controllers;

namespace FinCore.Api;

public sealed class FinancialAmountSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type != typeof(AccountOperationRequest) && context.Type != typeof(TransferRequest)) return;
        if (schema is not OpenApiSchema target || target.Properties is null) return;
        target.Properties["amount"] = new OpenApiSchema
        {
            Type = JsonSchemaType.Number,
            Format = "decimal",
            Example = JsonValue.Create(100m),
            Description = "Positive JSON number in TRY, at most two decimal places; maximum 9999999999999999.99. Excess precision is rejected without rounding."
        };
        target.Required ??= new HashSet<string>();
        target.Required.Add("amount");
    }
}
