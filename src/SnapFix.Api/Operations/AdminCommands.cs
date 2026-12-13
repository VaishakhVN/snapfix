using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Operations;

/// <summary>
/// Account setup without the development seeder, run once from the API's container:
/// <code>
/// admin create-shop --name NAME --time-zone ZONE --currency CODE --locale LOCALE --owner-email EMAIL
/// admin add-staff --shop SHOP_ID --email EMAIL
/// admin add-counter-device --shop SHOP_ID --email EMAIL
/// admin reset-password --email OWNER_EMAIL
/// </code>
/// The password is entered hidden at a terminal, or piped in on standard input; never as an argument or in the environment.
/// It is never printed or logged. Each command creates everything or nothing. An account that exists already is left as it
/// is, its password included: running a command again never resets one. Only <c>reset-password</c> sets a password on an
/// existing account, and only an owner's: it is how an owner who forgot theirs gets back in (ADR 0018).
/// </summary>
public static class AdminCommands
{
    public const int Done = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int AlreadyExists = 3;

    private const string UsageText =
        """
        Usage:
          admin create-shop --name NAME --time-zone ZONE --currency CODE --locale LOCALE --owner-email EMAIL
          admin add-staff --shop SHOP_ID --email EMAIL
          admin add-counter-device --shop SHOP_ID --email EMAIL
          admin reset-password --email OWNER_EMAIL
          admin deactivate-shop --shop SHOP_ID
          admin activate-shop --shop SHOP_ID
        The password is read hidden at a terminal, or as one line from standard input.
        Exit codes: 0 done, 1 failed (nothing changed), 2 usage, 3 the account exists already (nothing changed).
        """;

    private static readonly Dictionary<string, string[]> Options = new(StringComparer.Ordinal)
    {
        ["create-shop"] = ["name", "time-zone", "currency", "locale", "owner-email"],
        ["add-staff"] = ["shop", "email"],
        ["add-counter-device"] = ["shop", "email"],
        ["reset-password"] = ["email"],
        ["deactivate-shop"] = ["shop"],
        ["activate-shop"] = ["shop"],
    };

    public static async Task<int> RunAsync(
        IServiceProvider services,
        IReadOnlyList<string> args,
        IPasswordReader passwords,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (args.Count == 0 || !Options.TryGetValue(args[0], out var names) || Parse(args, names) is not { } values)
        {
            await error.WriteLineAsync(UsageText);
            return Usage;
        }

        await ShopProvisioner.EnsureRolesAsync(services);
        return args[0] switch
        {
            "create-shop" => await CreateShopAsync(services, values, passwords, output, error, cancellationToken),
            "add-staff" => await AddAccountAsync(services, values, Roles.Staff, passwords, output, error, cancellationToken),
            "reset-password" => await ResetOwnerPasswordAsync(services, values, passwords, output, error, cancellationToken),
            "deactivate-shop" => await SetActiveAsync(services, values, false, output, error, cancellationToken),
            "activate-shop" => await SetActiveAsync(services, values, true, output, error, cancellationToken),
            _ => await AddAccountAsync(services, values, Roles.Counter, passwords, output, error, cancellationToken),
        };
    }

    /// <summary>Every option once, each with a value, and nothing else.</summary>
    private static Dictionary<string, string>? Parse(IReadOnlyList<string> args, string[] names)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Count; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Count)
            {
                return null;
            }

            var name = args[i][2..];
            if (!names.Contains(name) || !values.TryAdd(name, args[i + 1].Trim()))
            {
                return null;
            }
        }

        return names.All(values.ContainsKey) ? values : null;
    }

    private static async Task<int> CreateShopAsync(
        IServiceProvider services,
        Dictionary<string, string> values,
        IPasswordReader passwords,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var email = values["owner-email"];
        var shop = new ShopDefinition(values["name"], email, values["time-zone"], values["currency"], values["locale"]);
        var problems = ShopProfileRules.Validate(shop.Name, shop.TimeZone, shop.Currency, shop.Locale, ShopProfileRules.DefaultCapacity)
            .SelectMany(e => e.Value)
            .ToList();
        if (!IsEmail(email))
        {
            problems.Add("The owner's email is not valid.");
        }

        if (problems.Count > 0)
        {
            await error.WriteLineAsync(string.Join(Environment.NewLine, problems));
            return Failed;
        }

        if (await FindAsync(services, email) is { } existing)
        {
            await error.WriteLineAsync(
                $"An account with this email exists already, in shop {existing.TenantId}. Nothing was changed, and its password was not reset.");
            return AlreadyExists;
        }

        if (ReadPassword(passwords, "Owner's password", error) is not { } password)
        {
            return Failed;
        }

        try
        {
            var tenantId = await ShopProvisioner.ProvisionAsync(services, shop, password, cancellationToken);
            await output.WriteLineAsync($"Created shop {tenantId} with its owner {email}.");
            return Done;
        }
        catch (Exception exception) when (exception is InvalidOperationException or DbUpdateException)
        {
            // Rolled back: no shop and no owner. Identity's messages describe the rule, never the password.
            await error.WriteLineAsync($"Nothing was created. {Describe(exception)}");
            return Failed;
        }
    }

    private static async Task<int> AddAccountAsync(
        IServiceProvider services,
        Dictionary<string, string> values,
        string role,
        IPasswordReader passwords,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var email = values["email"];
        if (!Guid.TryParse(values["shop"], out var tenantId) || !IsEmail(email))
        {
            await error.WriteLineAsync("A shop ID and a valid email are required.");
            return Failed;
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (!await db.Tenants.AnyAsync(t => t.Id == tenantId, cancellationToken))
        {
            await error.WriteLineAsync("There is no shop with this ID.");
            return Failed;
        }

        if (await users.FindByEmailAsync(email) is { } existing)
        {
            var isSame = existing.TenantId == tenantId && (await users.GetRolesAsync(existing)).SequenceEqual([role]);
            await error.WriteLineAsync(isSame
                ? $"This {role} account exists already. Nothing was changed, and its password was not reset."
                : "An account with this email exists already, in another shop or with another role. Nothing was changed.");
            return isSame ? AlreadyExists : Failed;
        }

        if (ReadPassword(passwords, $"Password for {email}", error) is not { } password)
        {
            return Failed;
        }

        // One transaction for the account and its role: a failure leaves neither.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var account = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, TenantId = tenantId };
            Check(await users.CreateAsync(account, password));
            Check(await users.AddToRoleAsync(account, role));
            await transaction.CommitAsync(cancellationToken);
            await output.WriteLineAsync($"Added {role} account {email} to shop {tenantId}.");
            return Done;
        }
        catch (Exception exception) when (exception is InvalidOperationException or DbUpdateException)
        {
            await error.WriteLineAsync($"Nothing was created. {Describe(exception)}");
            return Failed;
        }
    }

    /// <summary>
    /// Sets a new password on an owner's account, on the shop's computer (ADR 0018). Whoever can run this can run Docker there,
    /// which already gives them the database: no weaker way in is added. In one update, it replaces the password's hash,
    /// clears any lockout and replaces the security stamp, which ends every sign-in of the account at its next request. A
    /// refused password, two entries that differ or a concurrent change write nothing: the old password still works.
    /// </summary>
    private static async Task<int> ResetOwnerPasswordAsync(
        IServiceProvider services,
        Dictionary<string, string> values,
        IPasswordReader passwords,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var email = values["email"];
        if (!IsEmail(email))
        {
            await error.WriteLineAsync("A valid email is required. Nothing was changed.");
            return Failed;
        }

        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = await users.FindByEmailAsync(email);
        // The same answer for no account and for one that is not an owner's: staff and devices are not reset here.
        if (account is null || await users.GetRolesAsync(account) is not [Roles.Owner])
        {
            await error.WriteLineAsync(
                "There is no owner account with this email. Only an owner's password is reset here. Nothing was changed.");
            return Failed;
        }

        if (ReadPassword(passwords, $"New password for {email}", error, "Nothing was changed.") is not { } password)
        {
            return Failed;
        }

        var problems = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var validation = await validator.ValidateAsync(users, account, password);
            problems.AddRange(validation.Errors.Select(e => e.Description));
        }

        if (problems.Count > 0)
        {
            await error.WriteLineAsync($"Nothing was changed. {string.Join(" ", problems)}");
            return Failed;
        }

        account.PasswordHash = users.PasswordHasher.HashPassword(account, password);
        account.LockoutEnd = null;
        account.AccessFailedCount = 0;
        account.SecurityStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        // One UPDATE, checked against the concurrency stamp read above: a change in between fails it, and nothing is written.
        var result = await users.UpdateAsync(account);
        if (!result.Succeeded)
        {
            await error.WriteLineAsync($"Nothing was changed. {string.Join(" ", result.Errors.Select(e => e.Description))}");
            return Failed;
        }

        SecurityEvents.PasswordReset(
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>().Logger(), account.Id, account.TenantId);
        await output.WriteLineAsync(
            $"Reset the password of owner {email} in shop {account.TenantId}. Every sign-in of this account has ended.");
        return Done;
    }

    /// <summary>
    /// Deactivates or reactivates a shop (ADR 0021). The log line is written after the change has committed, with IDs only.
    /// </summary>
    private static async Task<int> SetActiveAsync(
        IServiceProvider services,
        Dictionary<string, string> values,
        bool active,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(values["shop"], out var tenantId))
        {
            await error.WriteLineAsync("A shop ID is required. Nothing was changed.");
            return Failed;
        }

        await using var scope = services.CreateAsyncScope();
        var activation = scope.ServiceProvider.GetRequiredService<ShopActivation>();
        var (outcome, withdrawn) = active
            ? (await activation.ReactivateAsync(tenantId, cancellationToken), 0)
            : await activation.DeactivateAsync(tenantId, cancellationToken);
        switch (outcome)
        {
            case ShopActivationOutcome.NotFound:
                await error.WriteLineAsync("There is no shop with this ID. Nothing was changed.");
                return Failed;
            case ShopActivationOutcome.AlreadySo:
                await output.WriteLineAsync($"Shop {tenantId} is already {(active ? "active" : "inactive")}. Nothing was changed.");
                return Done;
        }

        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().Logger();
        if (active)
        {
            SecurityEvents.ShopReactivated(logger, tenantId);
            await output.WriteLineAsync(
                $"Reactivated shop {tenantId}. Its accounts can sign in again; no earlier sign-in or withdrawn reply returns.");
        }
        else
        {
            SecurityEvents.ShopDeactivated(logger, tenantId, withdrawn);
            await output.WriteLineAsync(
                $"Deactivated shop {tenantId}. Every sign-in of its accounts has ended, and {withdrawn} queued replies were withdrawn.");
        }

        return Done;
    }

    private static async Task<ApplicationUser?> FindAsync(IServiceProvider services, string email)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
    }

    private static string? ReadPassword(
        IPasswordReader passwords, string prompt, TextWriter error, string outcome = "Nothing was created.")
    {
        var password = passwords.Read(prompt);
        if (string.IsNullOrEmpty(password))
        {
            error.WriteLine($"No password was given, or the two entries differ. {outcome}");
            return null;
        }

        return password;
    }

    private static bool IsEmail(string value) =>
        MailAddress.TryCreate(value, out var address) && address.Address == value;

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }

    /// <summary>A database error's own message can quote values; it is not repeated.</summary>
    private static string Describe(Exception exception) =>
        exception is DbUpdateException ? "The database refused the change (is the email in use?)." : exception.Message;
}
