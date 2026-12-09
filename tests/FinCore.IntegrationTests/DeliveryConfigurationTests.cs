using Npgsql;
using FinCore.Infrastructure.Identity;

namespace FinCore.IntegrationTests;

[Trait("Category", "Delivery")]
public sealed class DeliveryConfigurationTests
{
    [Theory]
    [InlineData("dev", "127.0.0.1", 5433)]
    [InlineData("test", "127.0.0.1", 5434)]
    [InlineData("delivery", "delivery-db", 5432)]
    public void ConfigurationKeepsThreeTargetsAndSecretsSeparate(string environment, string host, int port)
    {
        var root = Path.Combine(FeatureFactory.Root, "TestResults", "delivery-config", Guid.NewGuid().ToString("N"));
        var secrets = Path.Combine(root, ".local", "secrets");
        Directory.CreateDirectory(secrets);
        File.WriteAllText(Path.Combine(secrets, environment + "-jwt-key"), new string('1', 128));
        File.WriteAllText(Path.Combine(secrets, environment + "-runtime"), "synthetic-config-only");
        var config = LocalConfiguration.Load(root, environment);
        var connection = new NpgsqlConnectionStringBuilder(config.RuntimeConnection);
        Assert.Equal(host, connection.Host); Assert.Equal(port, connection.Port);
        Assert.Equal("yui_" + environment, connection.Database);
        Assert.Equal("yui_" + environment + "_runtime", connection.Username);
        Assert.False(connection.IncludeErrorDetail);
        Assert.Equal(64, config.SigningKey.Length);
    }

    [Theory]
    [InlineData("production")]
    [InlineData("inallm")]
    [InlineData("../test")]
    public void UnknownEnvironmentIsRejectedBeforeSecretOrConnectionAccess(string environment)
        => Assert.Throws<InvalidOperationException>(() => LocalConfiguration.Load("nonexistent", environment));
}
