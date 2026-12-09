using System.Text.Json;

namespace FinCore.IntegrationTests;

[Trait("Category", "OpenApi")]
public sealed class OpenApiContractTests
{
    [Theory]
    [InlineData("AccountOperationRequest")]
    [InlineData("TransferRequest")]
    public async Task FinancialAmountIsRequiredNumericWithNumericExample(string name)
    {
        using var factory = new FeatureFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        Assert.Equal("FinCore — Financial Transaction System", document.RootElement.GetProperty("info").GetProperty("title").GetString());
        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name);
        var amount = schema.GetProperty("properties").GetProperty("amount");
        Assert.Equal("number", amount.GetProperty("type").GetString());
        Assert.Equal("decimal", amount.GetProperty("format").GetString());
        Assert.Equal(JsonValueKind.Number, amount.GetProperty("example").ValueKind);
        Assert.Equal(100m, amount.GetProperty("example").GetDecimal());
        Assert.Contains(schema.GetProperty("required").EnumerateArray(), x => x.GetString() == "amount");
    }
    [Theory]
    [InlineData("deposit")]
    [InlineData("withdraw")]
    [InlineData("transfer")]
    public async Task FinancialOperationsExposeRequiredHeaderAndActualResponses(string operation)
    {
        using var factory = new FeatureFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var post = document.RootElement.GetProperty("paths").GetProperty("/api/v1/transactions/" + operation).GetProperty("post");
        var header = Assert.Single(post.GetProperty("parameters").EnumerateArray(), p => p.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.Equal("header", header.GetProperty("in").GetString());
        Assert.True(header.GetProperty("required").GetBoolean());
        var schema = header.GetProperty("schema");
        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.Equal(1, schema.GetProperty("minLength").GetInt32());
        Assert.Equal(128, schema.GetProperty("maxLength").GetInt32());
        Assert.Equal("^[A-Za-z0-9._:-]+$", schema.GetProperty("pattern").GetString());
        var responses = post.GetProperty("responses");
        Assert.Contains("FinancialResult", responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        foreach (var code in new[] { "400", "401", "403", "404", "409", "429", "500", "503" })
            Assert.Contains("ProblemDetails", responses.GetProperty(code).GetProperty("content").GetProperty("application/problem+json").GetProperty("schema").GetProperty("$ref").GetString());
        var security = post.TryGetProperty("security", out var localSecurity) ? localSecurity : document.RootElement.GetProperty("security");
        Assert.True(security.GetArrayLength() > 0);
    }

    [Theory]
    [InlineData("/api/v1/customers", "CustomerView")]
    [InlineData("/api/v1/customers/{id}/accounts", "AccountView")]
    [InlineData("/api/v1/accounts", "AccountView")]
    public async Task CreationDocuments201InsteadOf200(string path, string expectedType)
    {
        using var factory = new FeatureFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var post = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty("post");
        var responses = post.GetProperty("responses");
        Assert.False(responses.TryGetProperty("200", out _));
        Assert.Contains(expectedType, responses.GetProperty("201").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        Assert.Contains("ProblemDetails", responses.GetProperty("400").GetProperty("content").GetProperty("application/problem+json").GetProperty("schema").GetProperty("$ref").GetString());
    }
}
