using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SnapFix.IntegrationTests.Fixtures;

/// <summary>
/// Hosts the real API in memory. Settings go through <c>UseSetting</c> because Program.cs reads
/// configuration before <c>Build()</c>, which later configuration callbacks would not affect.
/// </summary>
public class SnapFixApiFactory(string connectionString, IReadOnlyDictionary<string, string>? settings = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Database", connectionString);
        // Tests share one in-memory client address; keep the default login limit out of the way.
        builder.UseSetting("RateLimiting:Login:PermitLimit", "10000");
        builder.UseSetting("RateLimiting:Login:AccountPermitLimit", "10000");

        builder.UseSetting("Simulator:Enabled", "true"); // off unless turned on
        builder.UseSetting("Counter:Enabled", "true"); // off unless turned on

        foreach (var (key, value) in IntegrationFixture.StorageSettings)
        {
            builder.UseSetting(key, value);
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }
    }

    /// <summary>
    /// A client on https://localhost so the Secure auth and antiforgery cookies round-trip,
    /// as they do in a browser.
    /// </summary>
    public ApiClient CreateApiClient() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true,
    }));
}
