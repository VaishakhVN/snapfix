using System.Net;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

public sealed class HealthTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Liveness_does_not_depend_on_the_database()
    {
        await using var api = new SnapFixApiFactory(UnreachableDatabase);
        using var client = api.CreateClient();

        using var response = await client.GetAsync("/health/live", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readiness_is_healthy_when_the_database_is_reachable()
    {
        using var client = fixture.Api.CreateClient();

        using var response = await client.GetAsync("/health/ready", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readiness_is_unhealthy_when_the_database_is_unreachable()
    {
        await using var api = new SnapFixApiFactory(UnreachableDatabase);
        using var client = api.CreateClient();

        using var response = await client.GetAsync("/health/ready", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Responses_carry_security_headers_and_a_correlation_id()
    {
        using var client = fixture.Api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-ID", "test-correlation-123");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal("test-correlation-123", response.Headers.GetValues("X-Correlation-ID").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_correlation_ids_are_replaced()
    {
        using var client = fixture.Api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", "bad value with spaces <script>");

        using var response = await client.SendAsync(request, Ct);

        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.NotEqual("bad value with spaces <script>", correlationId);
        Assert.Matches("^[A-Za-z0-9._-]+$", correlationId);
    }

    private const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2";
}
