using System.Net.Http.Json;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.IntegrationTests.Fixtures;

/// <summary>Drives the API the way the SPA does: antiforgery token in a header, cookie session.</summary>
public sealed class ApiClient(HttpClient http) : IDisposable
{
    private string? _antiforgeryHeader;

    public HttpClient Http => http;

    public async Task RefreshAntiforgeryTokenAsync(CancellationToken cancellationToken)
    {
        var token = await http.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery", cancellationToken)
                    ?? throw new InvalidOperationException("No antiforgery token returned.");
        RemoveAntiforgeryToken();
        http.DefaultRequestHeaders.Add(token.HeaderName, token.Token);
        _antiforgeryHeader = token.HeaderName;
    }

    public void RemoveAntiforgeryToken()
    {
        if (_antiforgeryHeader is not null)
        {
            http.DefaultRequestHeaders.Remove(_antiforgeryHeader);
        }
    }

    public async Task<HttpResponseMessage> LoginAsync(string email, string password, CancellationToken cancellationToken)
    {
        await RefreshAntiforgeryTokenAsync(cancellationToken);
        var response = await http.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            // Antiforgery tokens are bound to the signed-in identity, so fetch a fresh one.
            await RefreshAntiforgeryTokenAsync(cancellationToken);
        }

        return response;
    }

    public Task SignInAsync(TestShop shop, CancellationToken cancellationToken) =>
        SignInAsync(shop.OwnerEmail, shop.OwnerPassword, cancellationToken);

    public async Task SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        using var response = await LoginAsync(email, password, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose() => http.Dispose();
}
