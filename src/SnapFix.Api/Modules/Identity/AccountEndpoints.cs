using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Identity;

/// <summary>
/// The owner manages the shop's staff and counter device accounts (ADR 0019). Owner accounts are never managed here: only the
/// shop computer's <c>admin</c> commands create or reset them (ADR 0018). <c>users</c> has no row-level security, so every
/// lookup names the shop from the cookie, and an account of another shop, an owner's, or none at all is the same 404.
/// </summary>
public static class AccountEndpoints
{
    private static readonly string[] ManagedRoles = [Roles.Staff, Roles.Counter];

    public static void MapAccountEndpoints(this RouteGroupBuilder api)
    {
        // Owners and staff choose the counter device for a session (ADR 0026). The default policy admits no counter device (ADR 0013).
        // The path stays out of /api/counter, which holds only the counter devices' own routes (EndpointGuardTests).
        api.MapGet("/shop/counter-devices", ListCounterDevices)
            .WithName("ListCounterDevices")
            .WithTags("Accounts")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        var accounts = api.MapGroup("/accounts")
            .WithTags("Accounts")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        accounts.MapGet("/", ListAccounts).WithName("ListAccounts");
        accounts.MapPost("/", CreateAccount)
            .WithName("CreateAccount")
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);
        accounts.MapPost("/{id:guid}/disable", DisableAccount)
            .WithName("DisableAccount")
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        accounts.MapPost("/{id:guid}/enable", EnableAccount)
            .WithName("EnableAccount")
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        accounts.MapPost("/{id:guid}/password", ResetAccountPassword)
            .WithName("ResetAccountPassword")
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>The shop's counter devices, by login email. Owners and staff read them; a counter device is refused (ADR 0013).</summary>
    internal static async Task<Ok<CounterDeviceList>> ListCounterDevices(
        IStaffDirectory staff, HttpResponse response, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new CounterDeviceList(await staff.ReadCounterDevicesAsync(cancellationToken)));
    }

    /// <summary>The shop's staff and counter device accounts, by email. Owner only.</summary>
    internal static async Task<Ok<List<AccountResponse>>> ListAccounts(
        AppDbContext db, ITenantContext tenant, TimeProvider time, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        // Every role of every account of the shop, in one query; then only the accounts whose one role is Staff or Counter.
        var rows = await (
                from user in db.Set<ApplicationUser>().AsNoTracking()
                join link in db.Set<IdentityUserRole<Guid>>() on user.Id equals link.UserId
                join role in db.Set<IdentityRole<Guid>>() on link.RoleId equals role.Id
                where user.TenantId == tenantId
                select new { user, Role = role.Name! })
            .ToListAsync(cancellationToken);
        var accounts = rows.GroupBy(r => r.user.Id)
            .Where(g => g.Count() == 1 && ManagedRoles.Contains(g.Single().Role, StringComparer.Ordinal))
            .Select(g => ToResponse(g.Single().user, g.Single().Role, time))
            .OrderBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return TypedResults.Ok(accounts);
    }

    /// <summary>
    /// Adds a staff or counter device account to the owner's shop. A staff member must change the password at their first
    /// sign-in; a counter device keeps it.
    /// </summary>
    internal static async Task<Results<Created<AccountResponse>, ValidationProblem, ProblemHttpResult>> CreateAccount(
        CreateAccountRequest request,
        ClaimsPrincipal owner,
        UserManager<ApplicationUser> users,
        AppDbContext db,
        ITenantContext tenant,
        ILoggerFactory loggers,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var email = request.Email?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            errors["email"] = ["Enter a valid email."];
        }

        if (!ManagedRoles.Contains(request.Role, StringComparer.Ordinal))
        {
            errors["role"] = ["Choose Staff or Counter."];
        }

        var account = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            TenantId = tenant.TenantId,
            MustChangePassword = request.Role == Roles.Staff,
        };
        if (await PasswordProblemsAsync(users, account, request.Password) is { Length: > 0 } problems)
        {
            errors["password"] = problems;
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await ListLimits.LockAsync(db, tenant.TenantId, "accounts", cancellationToken);
        var managed = await db.Database.SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM users u
                JOIN user_roles ur ON ur.user_id = u.id JOIN roles r ON r.id = ur.role_id
                WHERE u.tenant_id = {tenant.TenantId} AND r.name IN ({Roles.Staff}, {Roles.Counter})
                """)
            .SingleAsync(cancellationToken);
        if (managed >= ListLimits.StaffAndDevices)
        {
            return ListLimits.Reached("staff and device accounts", ListLimits.StaffAndDevices);
        }

        // Emails are unique across SnapFix. The answer does not say in which shop one is used.
        if (await users.FindByEmailAsync(email) is not null)
        {
            return EmailInUse();
        }

        try
        {
            // Both in the request's transaction (RequireTenant): a failure leaves neither the account nor its role.
            var created = await users.CreateAsync(account, request.Password);
            if (!created.Succeeded)
            {
                return created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName")
                    ? EmailInUse()
                    : TypedResults.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["email"] = created.Errors.Select(e => e.Description).ToArray(),
                    });
            }

            var role = await users.AddToRoleAsync(account, request.Role);
            if (!role.Succeeded)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The account could not be created.");
            }
        }
        catch (DbUpdateException)
        {
            // Two requests for one email at once: the unique index lets one through.
            return EmailInUse();
        }

        Log(loggers, SecurityEvents.AccountCreated, owner, account);
        return TypedResults.Created($"/api/accounts/{account.Id}", ToResponse(account, request.Role, time));
    }

    /// <summary>
    /// Disables a staff or counter device account: it cannot sign in, and every sign-in of it ends at its next request. A
    /// device's open counter session stays, for staff to see. Repeating it changes nothing.
    /// </summary>
    internal static Task<Results<Ok<AccountResponse>, ValidationProblem, ProblemHttpResult>> DisableAccount(
        Guid id, ClaimsPrincipal owner, UserManager<ApplicationUser> users, ITenantContext tenant, ILoggerFactory loggers,
        TimeProvider time) =>
        ChangeAsync(id, owner, users, tenant, loggers, time, SecurityEvents.AccountDisabled, (account, _) =>
        {
            if (account.DisabledAt is not null)
            {
                return false;
            }

            account.DisabledAt = time.GetUtcNow();
            return true;
        });

    /// <summary>
    /// Lets a disabled account sign in again. Its old sign-ins stay ended: they carry an old security stamp. Its lockout, if
    /// any, is Identity's own and is not touched. Repeating it changes nothing.
    /// </summary>
    internal static Task<Results<Ok<AccountResponse>, ValidationProblem, ProblemHttpResult>> EnableAccount(
        Guid id, ClaimsPrincipal owner, UserManager<ApplicationUser> users, ITenantContext tenant, ILoggerFactory loggers,
        TimeProvider time) =>
        ChangeAsync(id, owner, users, tenant, loggers, time, SecurityEvents.AccountEnabled, (account, _) =>
        {
            if (account.DisabledAt is null)
            {
                return false;
            }

            account.DisabledAt = null;
            return true;
        });

    /// <summary>
    /// Sets a new password on a staff or counter device account, clears its lockout, and ends every sign-in of it. A staff
    /// member must change it at their next sign-in; a counter device keeps it. A disabled account stays disabled.
    /// </summary>
    internal static async Task<Results<Ok<AccountResponse>, ValidationProblem, ProblemHttpResult>> ResetAccountPassword(
        Guid id,
        ResetAccountPasswordRequest request,
        ClaimsPrincipal owner,
        UserManager<ApplicationUser> users,
        ITenantContext tenant,
        ILoggerFactory loggers,
        TimeProvider time)
    {
        if (await FindManagedAsync(users, tenant, id) is not { } found)
        {
            return NotFound();
        }

        if (await PasswordProblemsAsync(users, found.Account, request.Password) is { Length: > 0 } problems)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["password"] = problems });
        }

        return await ChangeAsync(id, owner, users, tenant, loggers, time, SecurityEvents.OwnerReset, (account, role) =>
        {
            account.PasswordHash = users.PasswordHasher.HashPassword(account, request.Password);
            account.MustChangePassword = role == Roles.Staff;
            account.LockoutEnd = null;
            account.AccessFailedCount = 0;
            return true;
        });
    }

    /// <summary>
    /// Finds the account, applies the change and, if it changed anything, replaces the security stamp in the same update: one
    /// UPDATE, checked against the concurrency stamp read here. A change by someone else in between fails it with 409, and
    /// nothing is written.
    /// </summary>
    private static async Task<Results<Ok<AccountResponse>, ValidationProblem, ProblemHttpResult>> ChangeAsync(
        Guid id,
        ClaimsPrincipal owner,
        UserManager<ApplicationUser> users,
        ITenantContext tenant,
        ILoggerFactory loggers,
        TimeProvider time,
        string securityEvent,
        Func<ApplicationUser, string, bool> change)
    {
        if (await FindManagedAsync(users, tenant, id) is not { } found)
        {
            return NotFound();
        }

        var (account, role) = found;
        if (change(account, role))
        {
            account.SecurityStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
            var result = await users.UpdateAsync(account);
            if (!result.Succeeded)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "The account was changed by someone else. Reload and try again.");
            }

            Log(loggers, securityEvent, owner, account);
        }

        return TypedResults.Ok(ToResponse(account, role, time));
    }

    /// <summary>A staff or counter device account of this shop, and nothing else: not an owner, not another shop's.</summary>
    private static async Task<(ApplicationUser Account, string Role)?> FindManagedAsync(
        UserManager<ApplicationUser> users, ITenantContext tenant, Guid id)
    {
        var account = await users.FindByIdAsync(id.ToString());
        if (account is null || account.TenantId != tenant.TenantId)
        {
            return null;
        }

        return await users.GetRolesAsync(account) switch
        {
            [Roles.Staff] => (account, Roles.Staff),
            [Roles.Counter] => (account, Roles.Counter),
            _ => null,
        };
    }

    private static async Task<string[]> PasswordProblemsAsync(
        UserManager<ApplicationUser> users, ApplicationUser account, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return ["Enter a password."];
        }

        var problems = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            problems.AddRange((await validator.ValidateAsync(users, account, password)).Errors.Select(e => e.Description));
        }

        return [.. problems];
    }

    private static AccountResponse ToResponse(ApplicationUser account, string role, TimeProvider time) => new(
        account.Id,
        account.Email ?? "",
        role,
        account.DisabledAt is not null,
        account.MustChangePassword,
        account.LockoutEnd is { } end && end > time.GetUtcNow());

    private static void Log(ILoggerFactory loggers, string securityEvent, ClaimsPrincipal owner, ApplicationUser account) =>
        SecurityEvents.AccountChange(
            loggers.Logger(),
            securityEvent,
            Guid.Parse(owner.FindFirstValue(ClaimTypes.NameIdentifier)!),
            account.Id,
            account.TenantId);

    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "There is no such account in this shop.");

    private static ProblemHttpResult EmailInUse() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This email cannot be used for a new account.");
}
