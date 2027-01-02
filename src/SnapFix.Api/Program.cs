using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using NodaTime;
using SnapFix.Api.Development;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Counter;
using SnapFix.Api.Modules.Conversations.Photos;
using SnapFix.Api.Modules.Conversations.Simulator;
using SnapFix.Api.Modules.Estimates;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Inventory;
using SnapFix.Api.Modules.Scheduling;
using SnapFix.Api.Modules.Shops;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.WorkOrders;
using SnapFix.Api.Operations;

var builder = WebApplication.CreateBuilder(args);

// Don't advertise the server software ("Server: Kestrel") in every response.
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
}

var connectionString = builder.Configuration.GetConnectionString("Database");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Connection string 'Database' is not configured.");
}

// `SnapFix.Api preflight`: check stored profiles and exit, without starting the API (see README).
if (args is ["preflight"])
{
    return await ProfilePreflight.RunCommandAsync(connectionString, Console.Out, CancellationToken.None);
}

// Outside Development and Testing, no development or test setting may be on (see ProductionGuard).
if (ProductionGuard.Applies(builder.Environment)
    && ProductionGuard.Check(builder.Configuration, DateTimeOffset.UtcNow) is { Count: > 0 } problems)
{
    throw new InvalidOperationException(
        $"SnapFix refuses to start in {builder.Environment.EnvironmentName}: {string.Join(" ", problems)}");
}

// Outside Development and Testing, only a database at exactly this version (ADR 0017): ordinary startup never migrates, so
// an upgrade cannot skip its backup, and an older version never runs against a newer or partly upgraded database. Admin
// commands too.
if (ProductionGuard.Applies(builder.Environment))
{
    await DatabaseVersionGate.EnsureCurrentAsync(connectionString, CancellationToken.None);
}

// Sign-in cookies and antiforgery tokens are protected with these keys. Kept on persistent storage, they survive a restart
// or a new container, so nobody is signed out by an upgrade. In production they are encrypted at rest with a certificate of
// their own (ADR 0023; ProductionGuard requires it).
X509Certificate2? signInKeyCertificate = null;
if (builder.Configuration[ProductionGuard.DataProtectionKeysPath] is { Length: > 0 } keysPath)
{
    var dataProtection = builder.Services.AddDataProtection()
        .SetApplicationName("SnapFix")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
    if (builder.Configuration[SignInKeys.CertificatePathKey] is { Length: > 0 } certificatePath)
    {
        signInKeyCertificate = SignInKeys.LoadCertificate(
            certificatePath, builder.Configuration[SignInKeys.CertificatePasswordKey] ?? "");
        dataProtection.ProtectKeysWithCertificate(signInKeyCertificate).UnprotectKeysWithAnyCertificate(signInKeyCertificate);
    }
}

// Persistence and tenancy. Note: no EnableRetryOnFailure, because Npgsql's retrying execution
// strategy rejects the explicit transactions that TenantUnitOfWork relies on.
builder.Services.AddDbContext<AppDbContext>(options => AppDbContext.Configure(options, connectionString));
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
builder.Services.AddScoped<TenantUnitOfWork>();
builder.Services.AddScoped<ShopActivation>();
builder.Services.AddJobs(builder.Configuration);
if (builder.Environment.IsDevelopment() && string.IsNullOrEmpty(builder.Configuration["Photos:Root"]))
{
    // `dotnet run` outside Docker: a folder of this user's. Compose sets Photos__Root to its volume.
    builder.Configuration["Photos:Root"] = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapFix", "photos");
}

builder.Services.AddPhotoStore(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IClock>(SystemClock.Instance); // scheduling works in NodaTime instants

// Web
builder.Services.AddProblemDetails();
// Malformed JSON is a 400 everywhere, instead of an exception in Development.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
// The committed OpenAPI contract must be byte-identical on every machine (see OpenApiContractTests).
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        // The SPA calls the API on its own origin; a host-specific server URL would differ per machine.
        document.Servers?.Clear();
        return Task.CompletedTask;
    });
    options.AddOperationTransformer((operation, _, _) =>
    {
        // XML doc comments carry the OS's line endings; collapse them so Windows and Linux agree.
        operation.Summary = OpenApiText.Normalize(operation.Summary);
        operation.Description = OpenApiText.Normalize(operation.Description);
        return Task.CompletedTask;
    });
    options.AddSchemaTransformer((schema, _, _) =>
    {
        // Types and properties carry doc comments too.
        schema.Description = OpenApiText.Normalize(schema.Description);
        return Task.CompletedTask;
    });
});
builder.Services.AddSnapFixRateLimiting(builder.Configuration);
builder.Services.AddPhotoRequestLimits();
// Antiforgery refuses to issue a Secure-only cookie on a plain-HTTP request. The local stack runs on
// http://localhost, so local config (only) relaxes this; everywhere else it requires HTTPS.
var allowAntiforgeryOverHttp = builder.Configuration.GetValue<bool>("Security:AllowAntiforgeryOverHttp");
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = AntiforgeryValidationFilter.HeaderName;
    options.Cookie.Name = AntiforgeryValidationFilter.CookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = allowAntiforgeryOverHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);

// Modules
builder.Services.AddIdentityModule();
builder.Services.AddConversationsModule();
builder.Services.AddSchedulingModule();
builder.Services.AddWorkOrdersModule();
builder.Services.AddEstimatesModule();
builder.Services.AddInventoryModule();
builder.Services.AddAssistantModule(builder.Configuration);
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection(SimulatorOptions.SectionName));
builder.Services.AddOptions<CounterOptions>()
    .Bind(builder.Configuration.GetSection(CounterOptions.SectionName))
    .Validate(o => o.IsValid, $"{CounterOptions.SectionName} needs an idle timeout above zero and an absolute one from it to 4 hours.")
    .ValidateOnStart();
builder.Services.AddScoped<IShopLocaleReader, ShopLocaleReader>();
builder.Services.AddScoped<IShopStatus, ShopStatus>();
builder.Services.AddScoped<IShopConfigurationReader, ShopConfigurationReader>();
builder.Services.AddScoped<IShopCurrencyReader, ShopCurrencyReader>();

var app = builder.Build();

// `SnapFix.Api admin ...`: account setup without the development seeder, then exit (see README).
if (args is ["admin", .. var adminArgs])
{
    return await AdminCommands.RunAsync(
        app.Services, adminArgs, new ConsolePasswordReader(), Console.Out, Console.Error, CancellationToken.None);
}

if (ProductionGuard.Applies(app.Environment) && TlsCertificateCheck.Expiry(app.Configuration) is { } expiry
    && expiry - DateTimeOffset.UtcNow < TlsCertificateCheck.RenewalWarning)
{
    app.Logger.LogWarning(
        "The HTTPS certificate expires on {Expiry:yyyy-MM-dd}. Renew it with the cert tool (README \"HTTPS on the shop's network\").",
        expiry);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();

// The production SPA build is copied into wwwroot, so the app is served from one origin.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseAuthorization();
app.UseRequestLimits();

app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });

if (!app.Environment.IsProduction())
{
    app.MapOpenApi();
}

var api = app.MapGroup("/api").AddEndpointFilter<AntiforgeryValidationFilter>();
api.MapAuthEndpoints();
api.MapAccountEndpoints();
api.MapJobOperationsEndpoints();
api.MapShopEndpoints();
api.MapAvailabilityEndpoints();
api.MapBookingEndpoints();
api.MapWorkOrderEndpoints();
api.MapEstimateEndpoints();
api.MapPartUseEndpoints();
api.MapInventoryEndpoints();
api.MapConversationEndpoints();
api.MapAssistantEndpoints();
api.MapPhotoEndpoints();
if (app.Configuration.GetValue<bool>($"{SimulatorOptions.SectionName}:{nameof(SimulatorOptions.Enabled)}"))
{
    api.MapSimulatorEndpoints();
}

var counter = app.Services.GetRequiredService<IOptions<CounterOptions>>().Value;
if (counter.Enabled)
{
    api.MapCounterEndpoints(app.Environment, counter);
}

// Unknown /api routes are 404s, never the SPA's index.html.
app.Map("/api/{**rest}", () => TypedResults.NotFound())
    .WithName("ApiNotFound")
    .ClassifyWrite(WriteKind.Other) // accepts every method, but changes nothing
    .ExcludeFromDescription();
app.MapFallbackToFile("index.html");

app.Services.GetRequiredService<PhotoStore>().Prepare(app.Services.GetRequiredService<TimeProvider>());

// Before the key ring is first read: no key stays that is not encrypted to this certificate (ADR 0023). Their sign-ins end.
if (signInKeyCertificate is not null
    && SignInKeys.RemoveKeysNotProtectedBy(builder.Configuration[ProductionGuard.DataProtectionKeysPath]!, signInKeyCertificate)
        is > 0 and var removedKeys)
{
    app.Logger.LogWarning(
        "Removed {Count} sign-in key(s) not encrypted to the sign-in key certificate; their sign-ins have ended", removedKeys);
}

await DevSeeder.SeedAsync(app, CancellationToken.None);

await app.RunAsync();
return 0;

/// <summary>Entry point; public so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
