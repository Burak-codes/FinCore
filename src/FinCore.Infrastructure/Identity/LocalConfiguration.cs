using Npgsql;

namespace FinCore.Infrastructure.Identity;

public sealed record LocalConfiguration(string EnvironmentName, string RuntimeConnection, byte[] SigningKey, string Root)
{
    public const string Issuer = "urn:yui:local";
    public const string Audience = "urn:yui:api";
    public static LocalConfiguration Load(string root, string environment)
    {
        if (environment is not ("dev" or "test" or "delivery")) throw new InvalidOperationException("Invalid FinCore environment.");
        var secretRoot = Path.Combine(root, ".local", "secrets");
        var key = Convert.FromHexString(File.ReadAllText(Path.Combine(secretRoot, $"{environment}-jwt-key")).Trim());
        if (key.Length != 64) throw new InvalidOperationException("Invalid local signing configuration.");
        var connection = new NpgsqlConnectionStringBuilder
        {
            // Delivery has one fixed isolated Compose target; local dev/test targets stay fixed.
            Host = environment == "delivery" ? "delivery-db" : "127.0.0.1",
            Port = environment == "delivery" ? 5432 : environment == "dev" ? 5433 : 5434,
            Database = $"yui_{environment}", Username = $"yui_{environment}_runtime",
            Password = File.ReadAllText(Path.Combine(secretRoot, $"{environment}-runtime")).Trim(),
            Timeout = 5, CommandTimeout = 10, IncludeErrorDetail = false
        }.ConnectionString;
        return new(environment, connection, key, root);
    }
}
