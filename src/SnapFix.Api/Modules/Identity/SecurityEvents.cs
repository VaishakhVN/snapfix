namespace SnapFix.Api.Modules.Identity;

/// <summary>
/// Account security events, as structured log entries in their own category (ADR 0018). They name the account and its shop
/// by ID only: never an email, a password, a cookie, a token or a security stamp.
/// </summary>
public static class SecurityEvents
{
    public const string Category = "SnapFix.Security";

    public const string AdminReset = "password-reset-by-admin";
    public const string OwnChange = "password-changed";
    public const string OwnChangeRefused = "password-change-refused";
    public const string AccountCreated = "account-created";
    public const string AccountDisabled = "account-disabled";
    public const string AccountEnabled = "account-enabled";
    public const string OwnerReset = "password-reset-by-owner";
    public const string ShopDeactivation = "shop-deactivated";
    public const string ShopReactivation = "shop-reactivated";

    public static ILogger Logger(this ILoggerFactory loggers) => loggers.CreateLogger(Category);

    /// <summary>The shop computer's <c>admin deactivate-shop</c> committed (ADR 0021). Written after the commit.</summary>
    public static void ShopDeactivated(ILogger logger, Guid tenantId, int withdrawnReplies) =>
        logger.LogWarning(
            "Security event {SecurityEvent}: shop {TenantId}; every sign-in ended, {WithdrawnReplies} queued replies withdrawn",
            ShopDeactivation, tenantId, withdrawnReplies);

    /// <summary>The shop computer's <c>admin activate-shop</c> committed (ADR 0021). Written after the commit.</summary>
    public static void ShopReactivated(ILogger logger, Guid tenantId) =>
        logger.LogWarning("Security event {SecurityEvent}: shop {TenantId}", ShopReactivation, tenantId);

    /// <summary>The shop computer's <c>admin reset-password</c> set a new password; every sign-in of the account ended.</summary>
    public static void PasswordReset(ILogger logger, Guid userId, Guid tenantId) =>
        logger.LogWarning(
            "Security event {SecurityEvent}: account {UserId} in shop {TenantId}; every sign-in of the account ended",
            AdminReset, userId, tenantId);

    /// <summary>A signed-in account changed its own password; its other sign-ins ended.</summary>
    public static void PasswordChange(ILogger logger, Guid userId, Guid tenantId) =>
        logger.LogInformation(
            "Security event {SecurityEvent}: account {UserId} in shop {TenantId}; its other sign-ins ended",
            OwnChange, userId, tenantId);

    /// <summary>A password change was refused: the current password was wrong, or the account is locked out.</summary>
    public static void PasswordChangeRefusal(ILogger logger, Guid userId, Guid tenantId) =>
        logger.LogWarning(
            "Security event {SecurityEvent}: account {UserId} in shop {TenantId}; wrong current password or locked out",
            OwnChangeRefused, userId, tenantId);

    /// <summary>
    /// The shop's owner changed a staff or counter device account (ADR 0019): created it, disabled it, enabled it, or reset its
    /// password. Disabling and a reset end every sign-in of the account. Logged inside the request's transaction, before it
    /// commits: not proof that the change was committed. The account's row is the record.
    /// </summary>
    public static void AccountChange(ILogger logger, string securityEvent, Guid ownerId, Guid userId, Guid tenantId) =>
        logger.LogWarning(
            "Security event {SecurityEvent}: account {UserId} in shop {TenantId}, by owner {OwnerId}",
            securityEvent, userId, tenantId, ownerId);
}
