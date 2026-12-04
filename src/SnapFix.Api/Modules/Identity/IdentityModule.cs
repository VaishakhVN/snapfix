using Microsoft.AspNetCore.Identity;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Identity;

public static class IdentityModule
{
    public const string AuthCookieName = "snapfix.auth";

    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddScoped<IStaffDirectory, StaffDirectory>();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthorizationPolicies.ManageShopConfiguration, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(Roles.Owner));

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
            .AddSignInManager()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<TenantClaimsPrincipalFactory>();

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
}
