using SnapFix.Api.Development;

namespace SnapFix.IntegrationTests.Fixtures;

public sealed record TestShop(Guid TenantId, string Name, string OwnerEmail, string OwnerPassword)
{
    public const string DefaultPassword = "Integration-Test-Passw0rd!";

    /// <summary>Provisions a uniquely named shop and owner so tests never depend on each other's data.</summary>
    public static async Task<TestShop> CreateAsync(
        IServiceProvider services, CancellationToken cancellationToken, string timeZone = "Europe/Berlin")
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var definition = new ShopDefinition($"Test Shop {suffix}", $"owner-{suffix}@example.test", timeZone, "EUR", "de-DE");
        var tenantId = await ShopProvisioner.ProvisionAsync(services, definition, DefaultPassword, cancellationToken);
        return new TestShop(tenantId, definition.Name, definition.OwnerEmail, DefaultPassword);
    }
}
