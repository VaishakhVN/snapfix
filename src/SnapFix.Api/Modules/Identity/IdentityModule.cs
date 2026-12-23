using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Identity;

public static class IdentityModule
{
    public const string AuthCookieName = "snapfix.auth";

    /// <summary>Present while the account's password is a temporary one the owner set (ADR 0019).</summary>
    public const string MustChangePasswordClaimType = "snapfix:must_change_password";

    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddScoped<IStaffDirectory, StaffDirectory>();
        services.AddScoped<ICounterDevices, CounterDevices>();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        // The default policy, which every plain RequireAuthorization() uses, admits owners and staff only. A counter device
        // is signed in too, so "signed in" alone would let it read the inbox, photos and bookings (ADR 0013). Neither the
        // default policy nor the owner's admits a person who must first change a temporary password (ADR 0019).
        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireAssertion(c => IsStaff(c.User) && !MustChangePassword(c.User))
                .Build())
            .AddPolicy(AuthorizationPolicies.ManageShopConfiguration, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(Roles.Owner)
                .RequireAssertion(c => IsStaff(c.User) && !MustChangePassword(c.User)))
            .AddPolicy(AuthorizationPolicies.OwnPassword, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(c => IsStaff(c.User)))
            .AddPolicy(AuthorizationPolicies.SignedIn, policy => policy.RequireAuthenticatedUser())
            .AddPolicy(AuthorizationPolicies.CounterDevice, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(c => c.User.IsInRole(Roles.Counter) && !c.User.IsInRole(Roles.Owner) && !c.User.IsInRole(Roles.Staff)));

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager<ShopSignInManager>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<TenantClaimsPrincipalFactory>();

        // Every request checks the cookie's security stamp against the account's (ADR 0018). A password reset or change
        // replaces the stamp, so every other sign-in of the account ends at its next request, on every route, instead of
        // within Identity's default 30 minutes. The cost is one lookup of the account per signed-in request.
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);

        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = AuthCookieName;
            options.Cookie.HttpOnly = true;                           // unreadable from JavaScript
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;  // HTTPS only (localhost is exempt in browsers)
            options.Cookie.SameSite = SameSiteMode.Strict;            // never sent on cross-site requests
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;

            // This is an API: answer with status codes instead of redirecting to a login page.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        return services;
    }

    private static bool MustChangePassword(ClaimsPrincipal user) => user.HasClaim(c => c.Type == MustChangePasswordClaimType);

    /// <summary>An owner or staff member, and not a counter device.</summary>
    private static bool IsStaff(ClaimsPrincipal user) =>
        (user.IsInRole(Roles.Owner) || user.IsInRole(Roles.Staff)) && !user.IsInRole(Roles.Counter);
}
